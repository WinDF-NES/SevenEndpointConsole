using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Screen frame → H.264 Annex-B access units, using the Media Foundation H.264
/// encoder MFT that ships with Windows. No third-party NuGet, no ffmpeg
/// sidecar: the client stays a single self-contained EXE.
///
/// Pipeline per frame: System.Drawing bitmap (32bpp) → BT.601 NV12 → encoder
/// input sample → output sample → length-prefixed NALUs rewritten to Annex-B,
/// prefixed with an AUD, and on keyframes with the SPS/PPS from the encoder's
/// MPEG sequence header. The web console feeds these straight into WebCodecs
/// VideoDecoder, which expects Annex-B for avc1.
///
/// The type is not thread-safe: create one per streaming session and drive it
/// from a single thread.
/// </summary>
public sealed class H264Encoder : IDisposable
{
    // ---- configuration -----------------------------------------------------
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Fps { get; private set; }
    public int BitrateKbps { get; private set; }
    public int KeyframeSec { get; private set; }

    /// <summary>avc1.PPCCLL derived from the SPS. Empty until the encoder has
    /// emitted its first sequence header.</summary>
    public string CodecString { get; private set; } = "";

    private readonly Action<string>? _log;

    // ---- COM / MF state ----------------------------------------------------
    private IMFTransform? _mft;
    private bool _mfStarted;
    private byte[] _nv12 = Array.Empty<byte>();
    private byte[] _spsPps = Array.Empty<byte>();          // Annex-B, no AUD
    private bool _providesSamples;                          // MFT_OUTPUT_STREAM_PROVIDES_SAMPLES
    private uint _outputCbSize;
    private long _sampleTime;                               // 100ns units
    private long _frameDuration;
    private bool _draining;
    private Bitmap? _scaled;
    private Graphics? _scaledG;

    public H264Encoder(int width, int height, int fps, int bitrateKbps, int keyframeSec, Action<string>? log = null)
    {
        // H.264 needs even dimensions (4:2:0 chroma).
        Width = Math.Max(2, width & ~1);
        Height = Math.Max(2, height & ~1);
        Fps = Math.Clamp(fps, 5, 60);
        BitrateKbps = Math.Clamp(bitrateKbps, 300, 12000);
        KeyframeSec = Math.Clamp(keyframeSec, 1, 10);
        _log = log;
        _frameDuration = 10_000_000L / Fps;
    }

    /// <summary>True when this Windows build can hand us an H.264 encoder MFT.</summary>
    public static bool IsAvailable()
    {
        try
        {
            var enc = new H264Encoder(640, 360, 24, 800, 2);
            enc.Dispose();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void EnsureOpen()
    {
        if (_mft is not null && !_draining) return;

        try
        {
            var hr = MFStartup(MF_VERSION, MFSTARTUP_FULL);
            if (hr < 0) throw new COMException("MFStartup failed", hr);
            _mfStarted = true;

            var clsid = ClsidH264Encoder;
            var iid = typeof(IMFTransform).GUID;
            hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out var obj);
            if (hr < 0) throw new COMException("CoCreateInstance(CMSH264EncoderMFT) failed", hr);
            _mft = (IMFTransform)obj;

            // MF_LOW_LATENCY has to be set before the types are negotiated: it
            // switches the encoder off its lookahead pipeline (which otherwise
            // holds ~10 frames, half a second at 24 fps, before the first output).
            if (_mft.GetAttributes(out var attrPtr) >= 0 && attrPtr != IntPtr.Zero)
            {
                try
                {
                    var attrs = (IMFAttributes)Marshal.GetObjectForIUnknown(attrPtr);
                    try
                    {
                        var hrLow = attrs.SetUINT32(ref MF_LOW_LATENCY, 1);
                        if (hrLow < 0) _log?.Invoke($"h264.lowlatency: 0x{hrLow:X8}");
                    }
                    finally { Marshal.ReleaseComObject(attrs); }
                }
                catch (Exception ex) { _log?.Invoke("h264.lowlatency EX: " + ex.Message); }
            }

            ConfigureTypes();
            if (_mft.GetOutputStreamInfo(0, out var info) >= 0)
            {
                _providesSamples = (info.dwFlags & 0x100) != 0;   // PROVIDES_SAMPLES
                _outputCbSize = info.cbSize;
                _log?.Invoke($"h264: output flags=0x{info.dwFlags:X} cbSize={info.cbSize}");
            }
            _nv12 = new byte[Width * Height * 3 / 2];
            _sampleTime = 0;
            _draining = false;
            _mft.ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, IntPtr.Zero);
            _mft.ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, IntPtr.Zero);
            _log?.Invoke($"h264: encoder open {Width}x{Height} {Fps}fps {BitrateKbps}kbps gop={KeyframeSec}s");
        }
        catch (Exception ex)
        {
            _log?.Invoke("h264.open EX: " + ex.Message);
            CloseEncoder();
            throw;
        }
    }

    private void ConfigureTypes()
    {
        var mft = _mft ?? throw new InvalidOperationException("no encoder");

        // --- output first: encoders derive their input constraints from it ---
        IMFMediaType? chosen = null;
        for (int i = 0; ; i++)
        {
            var hr = mft.GetOutputAvailableType(0, i, out var outType);
            if (hr == MF_E_NO_MORE_TYPES) break;
            Check(hr, "GetOutputAvailableType");
            if (outType.GetGUID(ref MF_MT_SUBTYPE, out var sub) >= 0 && sub == MFVideoFormat_H264)
            {
                chosen = outType;
                break;
            }
            Marshal.ReleaseComObject(outType);
        }
        if (chosen is null) throw new InvalidOperationException("encoder offers no H.264 output type");
        DumpType("available-out", chosen);

        try
        {
            var bitrate = (uint)(BitrateKbps * 1000);
            LogHr("set frame size", chosen.SetUINT64(ref MF_MT_FRAME_SIZE, Pack(Width, Height)));
            LogHr("set frame rate", chosen.SetUINT64(ref MF_MT_FRAME_RATE, Pack(Fps, 1)));
            LogHr("set par", chosen.SetUINT64(ref MF_MT_PIXEL_ASPECT_RATIO, Pack(1, 1)));
            LogHr("set bitrate", chosen.SetUINT32(ref MF_MT_AVG_BITRATE, bitrate));
            LogHr("set profile", chosen.SetUINT32(ref MF_MT_MPEG2_PROFILE, eAVEncH264VProfile_Main));
            LogHr("set level", chosen.SetUINT32(ref MF_MT_MPEG2_LEVEL, LevelFor(Width, Height, Fps)));
            LogHr("set interlace", chosen.SetUINT32(ref MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive));
            DumpType("tuned-out", chosen);
            Check(mft.SetOutputType(0, chosen, 0), "SetOutputType(H264)");
        }
        finally { Marshal.ReleaseComObject(chosen); }

        // --- input: NV12, progressive, 1:1 pixels --------------------------
        Check(MFCreateMediaType(out var inType), "MFCreateMediaType(in)");
        try
        {
            Check(inType.SetGUID(ref MF_MT_MAJOR_TYPE, ref MFMediaType_Video), "in major");
            Check(inType.SetGUID(ref MF_MT_SUBTYPE, ref MFVideoFormat_NV12), "in subtype");
            Check(inType.SetUINT64(ref MF_MT_FRAME_SIZE, Pack(Width, Height)), "in size");
            Check(inType.SetUINT64(ref MF_MT_FRAME_RATE, Pack(Fps, 1)), "in fps");
            Check(inType.SetUINT64(ref MF_MT_PIXEL_ASPECT_RATIO, Pack(1, 1)), "in par");
            Check(inType.SetUINT32(ref MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive), "in interlace");
            Check(mft.SetInputType(0, inType, 0), "SetInputType(NV12)");
        }
        finally { Marshal.ReleaseComObject(inType); }

        // Low-latency knobs live on ICodecAPI, not on the media type.
        if (_mft is ICodecAPI codec)
        {
            var gop = (uint)(Fps * KeyframeSec);
            SetCodecUInt(codec, ref CODECAPI_AVEncCommonLowLatency, 1);
            SetCodecUInt(codec, ref CODECAPI_AVEncMPVGOPSize, gop);
            SetCodecUInt(codec, ref CODECAPI_AVEncMPVDefaultBPictureCount, 0);
            SetCodecUInt(codec, ref CODECAPI_AVEncCommonRateControlMode, eAVEncCommonRateControlMode_CBR);
            SetCodecUInt(codec, ref CODECAPI_AVEncCommonMeanBitRate, (uint)(BitrateKbps * 1000));
            SetCodecUInt(codec, ref CODECAPI_AVEncH264CABACEnable, 0);
        }
        else
        {
            _log?.Invoke("h264: ICodecAPI unavailable, using media-type defaults");
        }
    }

    private void SetCodecUInt(ICodecAPI api, ref Guid guid, uint value)
    {
        try
        {
            var v = new Variant { vt = VT_UI4, ulVal = value };
            var hr = api.SetValue(ref guid, ref v);
            if (hr < 0) _log?.Invoke($"h264.codecapi {guid.ToString()[..8]} -> 0x{hr:X8}");
        }
        catch (Exception ex)
        {
            // Not every encoder implements every knob; the defaults still work.
            _log?.Invoke("h264.codecapi skip: " + ex.Message);
        }
    }

    private void LogHr(string what, int hr)
    {
        if (hr < 0) _log?.Invoke($"h264.{what}: 0x{hr:X8}");
    }

    private static readonly Dictionary<Guid, string> KnownAttr = new()
    {
        [new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f")] = "MAJOR_TYPE",
        [new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5")] = "SUBTYPE",
        [new Guid("1652c33d-d6b2-4012-b834-72030849a37d")] = "FRAME_SIZE",
        [new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0")] = "FRAME_RATE",
        [new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6")] = "PAR",
        [new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd")] = "INTERLACE",
        [new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e")] = "AVG_BITRATE",
        [new Guid("ad76a80b-2d5c-4e0b-b375-64e520137036")] = "MPEG2_PROFILE",
        [new Guid("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3")] = "MPEG_SEQUENCE_HEADER",
        [new Guid("c9173739-5e56-461c-b713-46fb995cb95f")] = "ALL_SAMPLES_INDEPENDENT",
        [new Guid("9d73ad16-2bd6-4e9e-8b8e-9c1f6a9e0f2f")] = "?",
    };

    /// <summary>Diagnostic: print the attributes a media type actually carries.</summary>
    private void DumpType(string label, IMFMediaType type)
    {
        if (_log is null) return;
        try
        {
            if (type.GetCount(out var count) < 0) return;
            var names = new List<string>();
            for (uint i = 0; i < count; i++)
            {
                if (type.GetItemByIndex(i, out var key, IntPtr.Zero) < 0) break;
                names.Add(KnownAttr.TryGetValue(key, out var n) ? n : key.ToString()[..8]);
            }
            _log($"h264.{label}: {count} attrs [ {string.Join(", ", names)} ]");
        }
        catch (Exception ex) { _log($"h264.{label} dump EX: {ex.Message}"); }
    }

    /// <summary>Encode one screen frame. Returns a complete Annex-B access unit,
    /// or null when the encoder needs another frame before it emits output.</summary>
    public byte[]? Encode(Bitmap screen)
    {
        EnsureOpen();
        var mft = _mft ?? throw new InvalidOperationException("no encoder");

        ToNv12(screen);

        IMFSample? sample = null;
        try
        {
            Check(MFCreateSample(out sample), "MFCreateSample");
            Check(MFCreateMemoryBuffer(_nv12.Length, out var buffer), "MFCreateMemoryBuffer");
            try
            {
                LogHr("buf.lock", buffer.Lock(out var ptr, out var maxLen, out var curLen));
                Marshal.Copy(_nv12, 0, ptr, _nv12.Length);
                LogHr("buf.unlock", buffer.Unlock());
                LogHr("buf.setlen", buffer.SetCurrentLength(_nv12.Length));
                var addHr = sample.AddBuffer(buffer);
                if (addHr < 0)
                {
                    sample.GetBufferCount(out var before);
                    _log?.Invoke($"h264.addbuffer 0x{addHr:X8} (buffers={before}, max={maxLen}, cur={curLen})");
                    Check(addHr, "AddBuffer");
                }
            }
            finally { Marshal.ReleaseComObject(buffer); }

            Check(sample.SetSampleTime(_sampleTime), "SetSampleTime");
            Check(sample.SetSampleDuration(_frameDuration), "SetSampleDuration");
            _sampleTime += _frameDuration;

            var hr = mft.ProcessInput(0, sample, 0);
            if (hr == MF_E_NOTACCEPTING)
            {
                // Encoder is still holding output; drain it first, then retry.
                var pending = DrainOutput();
                hr = mft.ProcessInput(0, sample, 0);
                Check(hr, "ProcessInput(retry)");
                return pending;
            }
            Check(hr, "ProcessInput");

            return DrainOutput();
        }
        finally
        {
            if (sample is not null) Marshal.ReleaseComObject(sample);
        }
    }

    private byte[]? DrainOutput()
    {
        var mft = _mft ?? throw new InvalidOperationException("no encoder");
        var buffers = new MFTOutputDataBuffer[1];
        var output = new List<byte>(256 * 1024);
        bool key = false;

        for (int guard = 0; guard < 8; guard++)
        {
            // The Microsoft H.264 encoder does not hand out its own output
            // samples: the caller must supply one (MFT_OUTPUT_STREAM_PROVIDES_
            // SAMPLES is absent), otherwise ProcessOutput returns E_INVALIDARG.
            IMFSample? provided = null;
            IMFMediaBuffer? providedBuf = null;
            IntPtr providedPtr = IntPtr.Zero;
            try
            {
                if (!_providesSamples)
                {
                    Check(MFCreateSample(out provided), "MFCreateSample(out)");
                    int size = (int)Math.Max(_outputCbSize, 1u << 20);
                    Check(MFCreateMemoryBuffer(size, out providedBuf), "MFCreateMemoryBuffer(out)");
                    Check(provided.AddBuffer(providedBuf), "out AddBuffer");
                    providedPtr = Marshal.GetIUnknownForObject(provided);
                    buffers[0].pSample = providedPtr;
                    buffers[0].dwStreamID = 0;
                    buffers[0].dwStatus = 0;
                    buffers[0].pEvents = IntPtr.Zero;
                }

                var hr = mft.ProcessOutput(0, 1, buffers, out _);
                if (hr == MF_E_TRANSFORM_NEED_MORE_INPUT) break;
                if (hr == MF_E_TRANSFORM_STREAM_CHANGE)
                {
                    // Encoder renegotiated (e.g. bitrate/profile change): re-apply.
                    ConfigureTypes();
                    continue;
                }
                Check(hr, "ProcessOutput");

                if (_providesSamples)
                {
                    var samplePtr = buffers[0].pSample;
                    if (samplePtr == IntPtr.Zero) continue;
                    var outSample = (IMFSample)Marshal.GetObjectForIUnknown(samplePtr);
                    try { ReadSample(outSample, output, ref key); }
                    finally { Marshal.ReleaseComObject(outSample); }
                }
                else if (provided is not null)
                {
                    ReadSample(provided, output, ref key);
                }
            }
            finally
            {
                if (providedPtr != IntPtr.Zero) Marshal.Release(providedPtr);
                if (providedBuf is not null) Marshal.ReleaseComObject(providedBuf);
                if (provided is not null) Marshal.ReleaseComObject(provided);
                buffers[0].pSample = IntPtr.Zero;
            }
        }

        if (output.Count == 0) return null;
        return BuildAccessUnit(output, key);
    }

    private void ReadSample(IMFSample sample, List<byte> output, ref bool key)
    {
        Check(sample.ConvertToContiguousBuffer(out var buf), "ConvertToContiguousBuffer");
        try
        {
            Check(buf.Lock(out var ptr, out _, out var cur), "out.Lock");
            if (cur > 0)
            {
                var data = new byte[cur];
                Marshal.Copy(ptr, data, 0, cur);
                AppendAnnexB(output, data, ref key);
            }
            buf.Unlock();
        }
        finally { Marshal.ReleaseComObject(buf); }
    }

    /// <summary>Rewrite AVCC (4-byte length prefixed) NALUs as Annex-B; passes
    /// already-Annex-B data through untouched.</summary>
    private static void AppendAnnexB(List<byte> sink, byte[] data, ref bool key)
    {
        if (data.Length < 4) return;

        bool annexB = (data[0] == 0 && data[1] == 0 && data[2] == 1)
                      || (data[0] == 0 && data[1] == 0 && data[2] == 0 && data[3] == 1);
        if (annexB)
        {
            sink.AddRange(data);
            for (int i = 0; i + 4 < data.Length; i++)
            {
                if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1 && (data[i + 3] & 0x1F) == 5)
                {
                    key = true;
                    break;
                }
            }
            return;
        }

        int pos = 0;
        while (pos + 4 <= data.Length)
        {
            int len = (data[pos] << 24) | (data[pos + 1] << 16) | (data[pos + 2] << 8) | data[pos + 3];
            pos += 4;
            if (len <= 0 || pos + len > data.Length) break;
            int nalType = data[pos] & 0x1F;
            if (nalType == 5) key = true;
            // Skip SPS/PPS the MFT may repeat inline — we prepend our own copy.
            if (nalType != 7 && nalType != 8)
            {
                sink.Add(0); sink.Add(0); sink.Add(0); sink.Add(1);
                for (int i = 0; i < len; i++) sink.Add(data[pos + i]);
            }
            pos += len;
        }
    }

    private byte[] BuildAccessUnit(List<byte> nalus, bool key)
    {
        if (key) RefreshSequenceHeader();

        // The Microsoft encoder already puts an AUD at the head of every access
        // unit. Prepending a second one would make one WS message look like two
        // access units to a strict splitter, so reuse theirs when present.
        int skip = LeadingAudLength(nalus);
        var au = new List<byte>(nalus.Count + 64);
        if (skip > 0)
        {
            for (int i = 0; i < skip; i++) au.Add(nalus[i]);
        }
        else
        {
            // AUD (type 9) with primary_pic_type 7 — decoders use it as an AU boundary.
            au.AddRange(new byte[] { 0, 0, 0, 1, 0x09, 0xF0 });
        }

        // A keyframe must carry its parameter sets; only add ours when the
        // encoder's own output does not already inline them.
        if (key && _spsPps.Length > 0 && !HasNalType(nalus, skip, 7)) au.AddRange(_spsPps);

        for (int i = skip; i < nalus.Count; i++) au.Add(nalus[i]);
        return au.ToArray();
    }

    /// <summary>Length of a leading AUD NAL (start code + type 9 + payload), or 0.</summary>
    private static int LeadingAudLength(List<byte> data)
    {
        int sc, payload;
        if (data.Count >= 6 && data[0] == 0 && data[1] == 0 && data[2] == 0 && data[3] == 1) { sc = 4; payload = 2; }
        else if (data.Count >= 5 && data[0] == 0 && data[1] == 0 && data[2] == 1) { sc = 3; payload = 2; }
        else return 0;
        if ((data[sc] & 0x1F) != 9) return 0;
        int len = sc + payload;
        // Guard against a malformed header with no following start code.
        return len <= data.Count ? len : 0;
    }

    private static bool HasNalType(List<byte> data, int from, int type)
    {
        for (int i = Math.Max(0, from); i + 3 < data.Count; i++)
        {
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1 && (data[i + 3] & 0x1F) == type)
                return true;
        }
        return false;
    }

    /// <summary>Cache SPS/PPS + codec string from the encoder's sequence header.</summary>
    private void RefreshSequenceHeader()
    {
        var mft = _mft;
        if (mft is null) return;
        try
        {
            var hr = mft.GetOutputCurrentType(0, out var type);
            if (hr < 0) return;
            try
            {
                if (type.GetBlobSize(ref MF_MT_MPEG_SEQUENCE_HEADER, out var size) < 0 || size < 8) return;
                byte[] blob;
                // GetAllocatedBlob (CoTaskMem) marshals reliably; the caller-
                // allocated byte[] overload silently produced zeros here.
                if (type.GetAllocatedBlob(ref MF_MT_MPEG_SEQUENCE_HEADER, out var raw, out var rawSize) >= 0
                    && raw != IntPtr.Zero && rawSize >= 8)
                {
                    blob = new byte[rawSize];
                    Marshal.Copy(raw, blob, 0, (int)rawSize);
                    Marshal.FreeCoTaskMem(raw);
                }
                else
                {
                    blob = new byte[size];
                    if (type.GetBlob(ref MF_MT_MPEG_SEQUENCE_HEADER, blob, size, out _) < 0) return;
                }

                _log?.Invoke($"h264.sps: {blob.Length} B, head={BitConverter.ToString(blob, 0, Math.Min(14, blob.Length))}");

                // The Windows encoder hands the sequence header back as Annex-B
                // (start code + 0x67 SPS + 0x68 PPS), not as an avcC record.
                // Both shapes are handled so a different MFT still works.
                bool annexHeader = (blob[0] == 0 && blob[1] == 0 && blob[2] == 1)
                                   || (blob[0] == 0 && blob[1] == 0 && blob[2] == 0 && blob[3] == 1);
                if (annexHeader)
                {
                    _spsPps = blob;
                    CodecString = CodecFromAnnexB(blob);
                    _log?.Invoke("h264.codec: " + CodecString);
                    return;
                }

                // avcC: [0]=1 [1..3]=profile/compat/level [4]=0xFC|lenSize
                //       [5]=0xE0|numSPS, then per SPS: 2-byte length + NAL
                int profile = blob[1], compat = blob[2], level = blob[3];
                CodecString = $"avc1.{profile:X2}{compat:X2}{level:X2}";

                var annex = new List<byte>();
                int pos = 5;
                int numSps = blob[pos++] & 0x1F;
                for (int i = 0; i < numSps && pos + 2 <= blob.Length; i++)
                {
                    int len = (blob[pos] << 8) | blob[pos + 1];
                    pos += 2;
                    if (pos + len > blob.Length) break;
                    annex.AddRange(new byte[] { 0, 0, 0, 1 });
                    for (int k = 0; k < len; k++) annex.Add(blob[pos + k]);
                    pos += len;
                }
                if (pos < blob.Length)
                {
                    int numPps = blob[pos++];
                    for (int i = 0; i < numPps && pos + 2 <= blob.Length; i++)
                    {
                        int len = (blob[pos] << 8) | blob[pos + 1];
                        pos += 2;
                        if (pos + len > blob.Length) break;
                        annex.AddRange(new byte[] { 0, 0, 0, 1 });
                        for (int k = 0; k < len; k++) annex.Add(blob[pos + k]);
                        pos += len;
                    }
                }
                if (annex.Count > 0) _spsPps = annex.ToArray();
            }
            finally { Marshal.ReleaseComObject(type); }
        }
        catch (Exception ex)
        {
            _log?.Invoke("h264.sps EX: " + ex.Message);
        }
    }

    /// <summary>avc1.PPCCLL from the first SPS in an Annex-B parameter-set blob.</summary>
    private static string CodecFromAnnexB(byte[] blob)
    {
        for (int i = 0; i + 6 < blob.Length; i++)
        {
            if (blob[i] == 0 && blob[i + 1] == 0 && blob[i + 2] == 1 && (blob[i + 3] & 0x1F) == 7)
                return $"avc1.{blob[i + 4]:X2}{blob[i + 5]:X2}{blob[i + 6]:X2}";
        }
        return "";
    }

    // ---- colour conversion -------------------------------------------------
    private unsafe void ToNv12(Bitmap screen)
    {
        // Scale once into a reusable buffer of exactly Width×Height.
        if (_scaled is null || _scaled.Width != Width || _scaled.Height != Height)
        {
            _scaledG?.Dispose();
            _scaled?.Dispose();
            _scaled = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            _scaledG = Graphics.FromImage(_scaled);
            _scaledG.InterpolationMode = InterpolationMode.Bilinear;
            _scaledG.PixelOffsetMode = PixelOffsetMode.Half;
        }
        _scaledG!.DrawImage(screen, 0, 0, Width, Height);

        var data = _scaled.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly,
                                    PixelFormat.Format32bppArgb);
        try
        {
            byte* src = (byte*)data.Scan0;
            int stride = data.Stride;
            // Browsers decode HD H.264 as BT.709; feeding BT.601 into a 709
            // stream shifts skin tones. Use 709 above 720p, 601 below.
            bool hd = Height >= 720;
            int yR = hd ? 47 : 66, yG = hd ? 157 : 129, yB = hd ? 16 : 25;
            int uR = hd ? -26 : -38, uG = hd ? -87 : -74, uB = hd ? 113 : 112;
            int vR = hd ? 113 : 112, vG = hd ? -102 : -94, vB = hd ? -11 : -18;
            fixed (byte* dst = _nv12)
            {
                byte* yPlane = dst;
                byte* uvPlane = dst + Width * Height;

                for (int y = 0; y < Height; y++)
                {
                    byte* row = src + (long)y * stride;
                    byte* yRow = yPlane + (long)y * Width;
                    for (int x = 0; x < Width; x++)
                    {
                        int b = row[x * 4], g = row[x * 4 + 1], r = row[x * 4 + 2];
                        yRow[x] = (byte)(((yR * r + yG * g + yB * b + 128) >> 8) + 16);
                    }
                }

                for (int y = 0; y < Height; y += 2)
                {
                    byte* row0 = src + (long)y * stride;
                    byte* row1 = row0 + stride;
                    for (int x = 0; x < Width; x += 2)
                    {
                        int b = row0[x * 4] + row1[x * 4] + row0[x * 4 + 4] + row1[x * 4 + 4];
                        int g = row0[x * 4 + 1] + row1[x * 4 + 1] + row0[x * 4 + 5] + row1[x * 4 + 5];
                        int r = row0[x * 4 + 2] + row1[x * 4 + 2] + row0[x * 4 + 6] + row1[x * 4 + 6];
                        *uvPlane++ = (byte)(((uR * r + uG * g + uB * b + 512) >> 10) + 128);  // U
                        *uvPlane++ = (byte)(((vR * r + vG * g + vB * b + 512) >> 10) + 128);  // V
                    }
                }
            }
        }
        finally { _scaled.UnlockBits(data); }
    }

    // ---- teardown ----------------------------------------------------------
    public void Dispose()
    {
        CloseEncoder();
        _scaledG?.Dispose();
        _scaled?.Dispose();
        _scaledG = null;
        _scaled = null;
    }

    private void CloseEncoder()
    {
        if (_mft is not null)
        {
            try
            {
                _mft.ProcessMessage(MFT_MESSAGE_NOTIFY_END_OF_STREAM, IntPtr.Zero);
                _mft.ProcessMessage(MFT_MESSAGE_COMMAND_FLUSH, IntPtr.Zero);
            }
            catch { }
            try { Marshal.ReleaseComObject(_mft); } catch { }
            _mft = null;
        }
        if (_mfStarted)
        {
            try { MFShutdown(); } catch { }
            _mfStarted = false;
        }
        _spsPps = Array.Empty<byte>();
        CodecString = "";
    }

    private static void Check(int hr, string what)
    {
        if (hr < 0) throw new COMException(what, hr);
    }

    private static ulong Pack(int hi, int lo) => ((ulong)(uint)hi << 32) | (uint)lo;

    /// <summary>Smallest H.264 level that fits the macroblock rate, so the
    /// encoder does not reject (level too low) or under-deliver (level too high).</summary>
    private static uint LevelFor(int width, int height, int fps)
    {
        long mbps = (long)((width + 15) / 16) * ((height + 15) / 16) * fps;
        if (mbps <= 108000) return 31;   // 3.1
        if (mbps <= 245760) return 40;   // 4.0
        if (mbps <= 522240) return 42;   // 4.2
        return 51;                        // 5.1
    }

    // ---- Media Foundation interop -----------------------------------------
    private const int MF_VERSION = 0x00020070;
    private const int MFSTARTUP_FULL = 0;
    private const int CLSCTX_INPROC_SERVER = 1;

    private const int MFT_MESSAGE_COMMAND_FLUSH = 0x00000000;
    private const int MFT_MESSAGE_NOTIFY_BEGIN_STREAMING = 0x10000000;
    private const int MFT_MESSAGE_NOTIFY_END_OF_STREAM = 0x10000002;
    private const int MFT_MESSAGE_NOTIFY_START_OF_STREAM = 0x10000003;

    private const int MF_E_NO_MORE_TYPES = unchecked((int)0xC00D36B9);
    private const int MF_E_TRANSFORM_NEED_MORE_INPUT = unchecked((int)0xC00D6D72);
    private const int MF_E_TRANSFORM_STREAM_CHANGE = unchecked((int)0xC00D6D78);
    private const int MF_E_NOTACCEPTING = unchecked((int)0xC00D36B5);

    private const int MFVideoInterlace_Progressive = 2;
    private const uint eAVEncH264VProfile_Main = 77;
    private const uint eAVEncCommonRateControlMode_CBR = 0;
    private const ushort VT_UI4 = 19;

    private static Guid ClsidH264Encoder = new("6ca50344-051a-4ded-9779-a43305165e35");
    private static Guid MFMediaType_Video = new("73646976-0000-0010-8000-00AA00389B71");
    private static Guid MFVideoFormat_NV12 = new("3231564E-0000-0010-8000-00AA00389B71");
    private static Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00AA00389B71");

    private static Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    private static Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    private static Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    private static Guid MF_MT_MPEG2_PROFILE = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    private static Guid MF_MT_MPEG2_LEVEL = new("96f66574-11c5-4015-8666-bff516436da7");
    private static Guid MF_LOW_LATENCY = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    private static Guid MF_MT_MPEG_SEQUENCE_HEADER = new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3");

    private static Guid CODECAPI_AVEncCommonLowLatency = new("9d3ecd55-89e8-490a-970a-0c9548d5a56e");
    private static Guid CODECAPI_AVEncMPVGOPSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    private static Guid CODECAPI_AVEncMPVDefaultBPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");
    private static Guid CODECAPI_AVEncCommonRateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    private static Guid CODECAPI_AVEncCommonMeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");
    private static Guid CODECAPI_AVEncH264CABACEnable = new("ee6cad62-d305-4248-a50e-e1b255f7caf8");

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFStartup(int version, int flags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFShutdown();

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateMediaType(out IMFMediaType type);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateSample(out IMFSample sample);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateMemoryBuffer(int maxLength, out IMFMediaBuffer buffer);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, int clsContext,
                                              ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
}
