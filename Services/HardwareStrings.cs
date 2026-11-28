using System;
using System.Collections.Generic;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Labels for the hardware / system block on the About page.
///
/// Kept out of <see cref="Localization"/> because it is one self-contained block
/// of 25 short words: each language is a single pipe-separated row in
/// <see cref="Keys"/> order, which keeps the eighteen translations readable
/// side by side instead of scattering them through a 4500-line table.
/// </summary>
public static class HardwareStrings
{
    /// <summary>Field order inside every pack. Must match the arrays below.</summary>
    private static readonly string[] Keys =
    {
        "Hw_Section", "Sys_Section",
        "Hw_CPU", "Hw_Ram", "Hw_Disk", "Hw_Touch", "Hw_GPU", "Hw_Vram", "Hw_Display",
        "Sys_OS", "Sys_Version", "Sys_Install", "Sys_Vmem", "Sys_Virt", "Sys_DirectX",
        "Hw_Cores", "Hw_Threads", "Hw_Slots", "Hw_Used", "Hw_Total",
        "Hw_TouchPoints", "Hw_None", "Hw_PageFile", "Val_On", "Val_Off",
    };

    private static readonly Dictionary<string, string[]> Packs = new()
    {
        ["zh-CN"] = new[]
        {
            "硬件信息", "系统信息",
            "处理器", "内存", "硬盘", "触摸", "显卡", "显存", "显示器",
            "操作系统", "系统版本", "安装日期", "虚拟内存", "虚拟化", "DirectX",
            "核", "线程", "插槽", "已用", "共",
            "点触控", "不支持", "分页文件", "已启用", "未启用",
        },
        ["zh-TW"] = new[]
        {
            "硬體資訊", "系統資訊",
            "處理器", "記憶體", "硬碟", "觸控", "顯示卡", "顯示記憶體", "顯示器",
            "作業系統", "系統版本", "安裝日期", "虛擬記憶體", "虛擬化", "DirectX",
            "核心", "執行緒", "插槽", "已用", "共",
            "點觸控", "不支援", "分頁檔", "已啟用", "未啟用",
        },
        ["en-GB"] = new[]
        {
            "Hardware", "System",
            "Processor", "Memory", "Storage", "Touch", "Graphics", "VRAM", "Display",
            "Operating system", "System version", "Installed on", "Virtual memory", "Virtualisation", "DirectX",
            "cores", "threads", "slots", "used", "total",
            "touch points", "Not supported", "Page file", "Enabled", "Disabled",
        },
        ["en-US"] = new[]
        {
            "Hardware", "System",
            "Processor", "Memory", "Storage", "Touch", "Graphics", "VRAM", "Display",
            "Operating system", "System version", "Installed on", "Virtual memory", "Virtualization", "DirectX",
            "cores", "threads", "slots", "used", "total",
            "touch points", "Not supported", "Page file", "Enabled", "Disabled",
        },
        ["ja-JP"] = new[]
        {
            "ハードウェア情報", "システム情報",
            "プロセッサ", "メモリ", "ストレージ", "タッチ", "グラフィックス", "ビデオメモリ", "ディスプレイ",
            "オペレーティングシステム", "システムバージョン", "インストール日", "仮想メモリ", "仮想化", "DirectX",
            "コア", "スレッド", "スロット", "使用中", "合計",
            "点タッチ", "非対応", "ページファイル", "有効", "無効",
        },
        ["ru-RU"] = new[]
        {
            "Оборудование", "Система",
            "Процессор", "Память", "Накопитель", "Сенсорный ввод", "Графика", "Видеопамять", "Дисплей",
            "Операционная система", "Версия системы", "Дата установки", "Виртуальная память", "Виртуализация", "DirectX",
            "ядер", "потоков", "слотов", "занято", "всего",
            "точек касания", "Не поддерживается", "Файл подкачки", "Включено", "Отключено",
        },
        ["es-ES"] = new[]
        {
            "Hardware", "Sistema",
            "Procesador", "Memoria", "Almacenamiento", "Táctil", "Gráficos", "VRAM", "Pantalla",
            "Sistema operativo", "Versión del sistema", "Instalación", "Memoria virtual", "Virtualización", "DirectX",
            "núcleos", "hilos", "ranuras", "usado", "total",
            "puntos táctiles", "No compatible", "Archivo de paginación", "Habilitado", "Deshabilitado",
        },
        ["ko-KR"] = new[]
        {
            "하드웨어 정보", "시스템 정보",
            "프로세서", "메모리", "저장소", "터치", "그래픽", "비디오 메모리", "디스플레이",
            "운영 체제", "시스템 버전", "설치 날짜", "가상 메모리", "가상화", "DirectX",
            "코어", "스레드", "슬롯", "사용", "전체",
            "터치 지점", "지원 안 함", "페이지 파일", "사용", "사용 안 함",
        },
        ["fr-FR"] = new[]
        {
            "Matériel", "Système",
            "Processeur", "Mémoire", "Stockage", "Tactile", "Graphiques", "VRAM", "Écran",
            "Système d’exploitation", "Version du système", "Installation", "Mémoire virtuelle", "Virtualisation", "DirectX",
            "cœurs", "threads", "emplacements", "utilisé", "total",
            "points tactiles", "Non pris en charge", "Fichier d’échange", "Activé", "Désactivé",
        },
        ["de-DE"] = new[]
        {
            "Hardware", "System",
            "Prozessor", "Arbeitsspeicher", "Datenträger", "Touch", "Grafik", "VRAM", "Anzeige",
            "Betriebssystem", "Systemversion", "Installiert am", "Virtueller Arbeitsspeicher", "Virtualisierung", "DirectX",
            "Kerne", "Threads", "Steckplätze", "belegt", "gesamt",
            "Berührungspunkte", "Nicht unterstützt", "Auslagerungsdatei", "Aktiviert", "Deaktiviert",
        },
        ["it-IT"] = new[]
        {
            "Hardware", "Sistema",
            "Processore", "Memoria", "Archiviazione", "Touch", "Grafica", "VRAM", "Schermo",
            "Sistema operativo", "Versione di sistema", "Installazione", "Memoria virtuale", "Virtualizzazione", "DirectX",
            "core", "thread", "slot", "utilizzato", "totale",
            "punti touch", "Non supportato", "File di paging", "Attivato", "Disattivato",
        },
        ["pt-BR"] = new[]
        {
            "Hardware", "Sistema",
            "Processador", "Memória", "Armazenamento", "Toque", "Gráficos", "VRAM", "Tela",
            "Sistema operacional", "Versão do sistema", "Instalação", "Memória virtual", "Virtualização", "DirectX",
            "núcleos", "threads", "slots", "usado", "total",
            "pontos de toque", "Não suportado", "Arquivo de paginação", "Habilitado", "Desabilitado",
        },
        ["vi-VN"] = new[]
        {
            "Phần cứng", "Hệ thống",
            "Bộ xử lý", "Bộ nhớ", "Lưu trữ", "Cảm ứng", "Đồ họa", "VRAM", "Màn hình",
            "Hệ điều hành", "Phiên bản hệ thống", "Ngày cài đặt", "Bộ nhớ ảo", "Ảo hóa", "DirectX",
            "nhân", "luồng", "khe", "đã dùng", "tổng",
            "điểm cảm ứng", "Không hỗ trợ", "Tệp hoán đổi", "Đã bật", "Đã tắt",
        },
        ["th-TH"] = new[]
        {
            "ฮาร์ดแวร์", "ระบบ",
            "โปรเซสเซอร์", "หน่วยความจำ", "ที่จัดเก็บ", "ทัช", "กราฟิก", "หน่วยความจำวิดีโอ", "จอภาพ",
            "ระบบปฏิบัติการ", "เวอร์ชันระบบ", "ติดตั้งเมื่อ", "หน่วยความจำเสมือน", "การจำลองเสมือน", "DirectX",
            "คอร์", "เธรด", "สล็อต", "ใช้ไป", "ทั้งหมด",
            "จุดสัมผัส", "ไม่รองรับ", "ไฟล์เพจ", "เปิดใช้งาน", "ปิดใช้งาน",
        },
        ["id-ID"] = new[]
        {
            "Perangkat keras", "Sistem",
            "Prosesor", "Memori", "Penyimpanan", "Sentuh", "Grafis", "VRAM", "Tampilan",
            "Sistem operasi", "Versi sistem", "Tanggal instalasi", "Memori virtual", "Virtualisasi", "DirectX",
            "inti", "utas", "slot", "terpakai", "total",
            "titik sentuh", "Tidak didukung", "File paging", "Aktif", "Nonaktif",
        },
        ["pl-PL"] = new[]
        {
            "Sprzęt", "System",
            "Procesor", "Pamięć", "Dysk", "Dotyk", "Karta graficzna", "Pamięć VRAM", "Ekran",
            "System operacyjny", "Wersja systemu", "Data instalacji", "Pamięć wirtualna", "Wirtualizacja", "DirectX",
            "rdzenie", "wątki", "gniazda", "użyto", "razem",
            "punkty dotyku", "Nieobsługiwane", "Plik wymiany", "Włączone", "Wyłączone",
        },
        ["tr-TR"] = new[]
        {
            "Donanım", "Sistem",
            "İşlemci", "Bellek", "Depolama", "Dokunmatik", "Ekran kartı", "VRAM", "Ekran",
            "İşletim sistemi", "Sistem sürümü", "Kurulum tarihi", "Sanal bellek", "Sanallaştırma", "DirectX",
            "çekirdek", "iş parçacığı", "yuva", "kullanılan", "toplam",
            "dokunma noktası", "Desteklenmiyor", "Sayfa dosyası", "Etkin", "Devre dışı",
        },
        ["ar-SA"] = new[]
        {
            "الأجهزة", "النظام",
            "المعالج", "الذاكرة", "التخزين", "اللمس", "الرسومات", "ذاكرة الفيديو", "الشاشة",
            "نظام التشغيل", "إصدار النظام", "تاريخ التثبيت", "الذاكرة الظاهرية", "المحاكاة الافتراضية", "DirectX",
            "أنوية", "مسارات", "فتحات", "مستخدم", "الإجمالي",
            "نقاط لمس", "غير مدعوم", "ملف الترحيل", "مُمكّن", "معطّل",
        },
    };

    /// <summary>Label for <paramref name="key"/> in the active UI language.</summary>
    public static string T(string key)
    {
        var index = Array.IndexOf(Keys, key);
        if (index < 0)
        {
            return key;
        }

        return Pack(Localization.Current, index)
            ?? Pack(Localization.FallbackId, index)
            ?? Pack("en-US", index)
            ?? key;
    }

    private static string? Pack(string language, int index)
    {
        // A pack that does not line up with the key list would silently shift
        // every label one slot; refuse it rather than show wrong words.
        return Packs.TryGetValue(language, out var row) && row.Length == Keys.Length
            ? row[index]
            : null;
    }
}
