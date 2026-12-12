#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""SevenEndpoint H.264 推流测试器（可选工具，不属于网站运行时依赖）。

依赖: pip install websockets
用法:
  python h264_publish.py --server wss://sevenep.newera2625.top --code ABC123 \
      --device <deviceId> --token <memberToken>
  # 用本地 H.264 文件测试:
  python h264_publish.py ... --input test.h264 --rate 24
"""
import argparse, asyncio, json, shlex, subprocess, sys, time
import websockets

AUD = b"\x00\x00\x01\x09"

def pop_aus(buf, eof=False):
    """从缓冲区切出完整访问单元；要求 ffmpeg 输出带 AUD（-x264-params aud=1）。"""
    out = []
    while True:
        if not buf:
            break
        i = buf.find(AUD)
        if i < 0:
            break
        if i > 0:
            # AUD 前的 SPS/PPS/SEI 归入下一个 AU
            buf = buf[i:]
        j = buf.find(AUD, 4)
        if j < 0:
            break
        out.append(buf[:j])
        buf = buf[j:]
    if eof and buf:
        out.append(buf)
        buf = b""
    return out, buf

async def run(args):
    url = args.server.rstrip("/") + "/api/teams/%s/push/%s?token=%s" % (
        args.code, args.device, args.token)
    async with websockets.connect(url, max_size=4 * 1024 * 1024) as ws:
        ready = await ws.recv()
        print("server:", ready)
        await ws.send(json.dumps({
            "type": "codec", "codec": args.codec,
            "width": args.width, "height": args.height, "fps": args.rate,
        }))
        print("codec:", await ws.recv())

        if args.input:
            f = open(args.input, "rb")
            async def chunks():
                while True:
                    b = f.read(65536)
                    if not b:
                        break
                    yield b
        else:
            cmd = shlex.split(args.ffmpeg)
            print("ffmpeg:", " ".join(cmd))
            proc = subprocess.Popen(cmd, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
            async def chunks():
                while True:
                    b = proc.stdout.read(65536)
                    if not b:
                        break
                    yield b

        buf = b""
        sent = 0
        t0 = time.time()
        async for chunk in chunks():
            buf += chunk
            aus, buf = pop_aus(buf)
            for au in aus:
                if not au:
                    continue
                await ws.send(au)
                sent += 1
                if args.input:
                    await asyncio.sleep(1.0 / max(1, args.rate))
                if sent % 48 == 0:
                    print("sent %d frames, %.1fs" % (sent, time.time() - t0))
        aus, buf = pop_aus(buf, eof=True)
        for au in aus:
            if au:
                await ws.send(au)
                sent += 1
        print("done, %d access units" % sent)
        await asyncio.sleep(0.5)

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--server", default="wss://sevenep.newera2625.top")
    ap.add_argument("--code", required=True)
    ap.add_argument("--device", required=True)
    ap.add_argument("--token", required=True)
    ap.add_argument("--codec", default="avc1.42E01F")
    ap.add_argument("--width", type=int, default=1920)
    ap.add_argument("--height", type=int, default=1080)
    ap.add_argument("--rate", type=int, default=24)
    ap.add_argument("--input", help="本地 .h264 文件；不填则启动 ffmpeg")
    ap.add_argument("--ffmpeg", default=(
        "ffmpeg -f gdigrab -framerate 24 -i desktop -vf scale=1920:-2 "
        "-c:v libx264 -profile:v baseline -level 3.1 -preset veryfast -tune zerolatency "
        "-g 48 -keyint_min 48 -b:v 2200k -maxrate 2200k -bufsize 1100k "
        "-x264-params aud=1 -f h264 pipe:1"))
    args = ap.parse_args()
    try:
        asyncio.run(run(args))
    except KeyboardInterrupt:
        pass

if __name__ == "__main__":
    main()
