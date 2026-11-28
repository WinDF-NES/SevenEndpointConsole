using System;
using System.Collections.Generic;
using System.Linq;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Labels for the access-control section of Settings and its dialogs.
///
/// Laid out the other way round from <see cref="Localization"/>: one row per
/// key, with the eighteen translations side by side in <see cref="Languages"/>
/// order. Translating one word across all languages on a single line is far
/// less error-prone than keeping eighteen forty-line tables in step, and a row
/// that does not carry exactly eighteen values is refused instead of silently
/// shifting every label by one slot.
/// </summary>
public static class AuthStrings
{
    private static readonly string[] Languages =
    {
        "zh-CN", "zh-TW", "en-GB", "en-US", "ja-JP", "ru-RU", "es-ES", "ko-KR",
        "fr-FR", "de-DE", "it-IT", "pt-BR", "vi-VN", "th-TH", "id-ID", "pl-PL",
        "tr-TR", "ar-SA",
    };

    private static readonly (string Key, string[] Values)[] Rows =
    {
        ("Mgmt", new[]
        {
            "管理", "管理", "Management", "Management", "管理", "Управление",
            "Administración", "관리", "Gestion", "Verwaltung", "Gestione",
            "Gerenciamento", "Quản lý", "การจัดการ", "Manajemen", "Zarządzanie",
            "Yönetim", "الإدارة",
        }),
        ("MgmtDesc", new[]
        {
            "在这里调整应用的策略、授权方式与访问限制。",
            "在這裡調整應用程式的策略、驗證方式與存取限制。",
            "Adjust the app's policies, authentication and access rules here.",
            "Adjust the app's policies, authentication and access rules here.",
            "アプリのポリシー、認証方式、アクセス制限をここで調整できます。",
            "Настраивайте здесь политики приложения, способы проверки и ограничения доступа.",
            "Ajuste aquí las directivas, la autenticación y las restricciones de acceso de la aplicación.",
            "앱의 정책, 인증 방식, 접근 제한을 여기에서 조정할 수 있습니다.",
            "Ajustez ici les stratégies, l'authentification et les restrictions d'accès de l'application.",
            "Passen Sie hier Richtlinien, Authentifizierung und Zugriffsbeschränkungen der App an.",
            "Modifica qui i criteri, l'autenticazione e le restrizioni di accesso dell'app.",
            "Ajuste aqui as políticas, a autenticação e as restrições de acesso do aplicativo.",
            "Điều chỉnh chính sách, cách xác thực và giới hạn truy cập của ứng dụng tại đây.",
            "ปรับนโยบาย วิธี ยืนยันตัวตน และข้อจำกัดการเข้าถึงของแอปได้ที่นี่",
            "Sesuaikan kebijakan, autentikasi, dan batasan akses aplikasi di sini.",
            "Dostosuj tutaj zasady, uwierzytelnianie i ograniczenia dostępu aplikacji.",
            "Uygulamanın ilkelerini, kimlik doğrulamasını ve erişim kısıtlarını burada ayarlayın.",
            "اضبط سياسات التطبيق وطرق التحقق وقيود الوصول هنا.",
        }),
        ("LockFooter", new[]
        {
            "若有问题，请前往 {0}", "若有問題，請前往 {0}", "For help, visit {0}",
            "For help, visit {0}", "問題がある場合は {0} をご覧ください",
            "Если возникли проблемы, посетите {0}", "Si tiene problemas, visite {0}",
            "문제가 있으면 {0}을(를) 방문하세요", "En cas de problème, rendez-vous sur {0}",
            "Bei Problemen besuchen Sie {0}", "Per assistenza, visita {0}",
            "Em caso de problemas, visite {0}", "Nếu gặp sự cố, hãy truy cập {0}",
            "หากมีปัญหา โปรดไปที่ {0}", "Jika ada masalah, kunjungi {0}",
            "W razie problemów odwiedź {0}", "Sorun varsa {0} adresine gidin",
            "إذا كانت لديك مشكلة، تفضل بزيارة {0}",
        }),
        ("LockTitle", new[]
        {
            "你的 Windows PC 已停用", "您的 Windows PC 已停用",
            "Your Windows PC is disabled", "Your Windows PC is disabled",
            "Windows PC は使用できません", "Ваш компьютер Windows заблокирован",
            "Tu PC Windows está deshabilitado", "Windows PC가 사용 중지되었습니다",
            "Votre PC Windows est désactivé", "Ihr Windows-PC ist deaktiviert",
            "Il tuo PC Windows è disattivato", "Seu PC Windows está desativado",
            "PC Windows của bạn đã bị vô hiệu hóa", "พีซี Windows ของคุณถูกปิดใช้งาน",
            "PC Windows Anda dinonaktifkan", "Twój komputer Windows jest wyłączony",
            "Windows PC'niz devre dışı bırakıldı", "تم تعطيل جهاز Windows الخاص بك",
        }),
        ("LockBody", new[]
        {
            "多次输入错误的密码，管理访问已被临时停用。",
            "多次輸入錯誤的密碼，管理存取已被暫時停用。",
            "Too many incorrect password attempts. Management access is temporarily disabled.",
            "Too many incorrect password attempts. Management access is temporarily disabled.",
            "パスワードの入力ミスが続いたため、管理アクセスを一時的に停止しました。",
            "Слишком много неверных попыток. Доступ к управлению временно заблокирован.",
            "Demasiados intentos incorrectos. El acceso de administración está deshabilitado temporalmente.",
            "암호를 너무 여러 번 잘못 입력했습니다. 관리 액세스가 일시적으로 중지되었습니다.",
            "Trop de tentatives incorrectes. L'accès à la gestion est temporairement désactivé.",
            "Zu viele falsche Versuche. Der Verwaltungszugriff ist vorübergehend deaktiviert.",
            "Troppi tentativi errati. L'accesso alla gestione è temporaneamente disattivato.",
            "Muitas tentativas incorretas. O acesso de gerenciamento está temporariamente desativado.",
            "Nhập sai mật khẩu quá nhiều lần. Quyền quản lý tạm thời bị vô hiệu hóa.",
            "กรอกรหัสผ่านผิดหลายครั้ง การเข้าถึงการจัดการถูกปิดใช้งานชั่วคราว",
            "Terlalu banyak percobaan salah. Akses manajemen dinonaktifkan sementara.",
            "Zbyt wiele błędnych prób. Dostęp do zarządzania jest tymczasowo wyłączony.",
            "Çok fazla hatalı deneme. Yönetim erişimi geçici olarak devre dışı.",
            "محاولات خاطئة كثيرة جدًا. تم تعطيل الوصول إلى الإدارة مؤقتًا.",
        }),
        ("LockRetryM", new[]
        {
            "请在 {0} 分钟后再试", "請在 {0} 分鐘後再試", "Try again in {0} min",
            "Try again in {0} min", "{0} 分後にもう一度お試しください",
            "Повторите попытку через {0} мин", "Inténtalo de nuevo en {0} min",
            "{0}분 후에 다시 시도하세요", "Réessayez dans {0} min",
            "Erneut versuchen in {0} Min.", "Riprova tra {0} min",
            "Tente novamente em {0} min", "Thử lại sau {0} phút",
            "ลองอีกครั้งใน {0} นาที", "Coba lagi dalam {0} menit",
            "Spróbuj ponownie za {0} min", "{0} dakika sonra tekrar deneyin",
            "حاول مرة أخرى بعد {0} دقيقة",
        }),
        ("LockRetryS", new[]
        {
            "请在 {0} 秒后再试", "請在 {0} 秒後再試", "Try again in {0} s",
            "Try again in {0} s", "{0} 秒後にもう一度お試しください",
            "Повторите попытку через {0} с", "Inténtalo de nuevo en {0} s",
            "{0}초 후에 다시 시도하세요", "Réessayez dans {0} s",
            "Erneut versuchen in {0} Sek.", "Riprova tra {0} s",
            "Tente novamente em {0} s", "Thử lại sau {0} giây",
            "ลองอีกครั้งใน {0} วินาที", "Coba lagi dalam {0} detik",
            "Spróbuj ponownie za {0} s", "{0} saniye sonra tekrar deneyin",
            "حاول مرة أخرى بعد {0} ثانية",
        }),
        ("MgmtLocked", new[]
        {
            "管理设置已锁定", "管理設定已鎖定", "Management locked", "Management locked",
            "管理設定はロックされています", "Управление заблокировано", "Gestión bloqueada",
            "관리 잠김", "Gestion verrouillée", "Verwaltung gesperrt", "Gestione bloccata",
            "Gerenciamento bloqueado", "Quản lý đã khóa", "การจัดการถูกล็อก",
            "Manajemen terkunci", "Zarządzanie zablokowane", "Yönetim kilitli",
            "الإدارة مقفلة",
        }),
        ("MgmtLockedDesc", new[]
        {
            "离开此页面后自动锁定。请验证身份后继续。",
            "離開此頁面後自動鎖定。請驗證身分後繼續。",
            "Locks as soon as you leave this page. Verify to continue.",
            "Locks as soon as you leave this page. Verify to continue.",
            "このページを離れると自動的にロックされます。本人確認後に続行してください。",
            "Блокируется, как только вы покинете страницу. Подтвердите личность.",
            "Se bloquea al salir de la página. Verifique para continuar.",
            "이 페이지를 떠나면 바로 잠깁니다. 인증 후 계속하세요.",
            "Se verrouille dès que vous quittez la page. Vérifiez pour continuer.",
            "Sperrt, sobald die Seite verlassen wird. Bitte verifizieren.",
            "Si blocca appena si esce dalla pagina. Verifica per continuare.",
            "Bloqueia assim que sair da página. Verifique para continuar.",
            "Tự khóa ngay khi rời trang. Hãy xác thực để tiếp tục.",
            "ล็อกทันทีเมื่อออกจากหน้านี้ โปรดยืนยันตัวตน",
            "Terkunci begitu meninggalkan halaman ini. Verifikasi untuk lanjut.",
            "Blokuje się po opuszczeniu strony. Zweryfikuj, aby kontynuować.",
            "Sayfadan ayrılır ayrılmaz kilitlenir. Doğrulayıp devam edin.",
            "يُقفل فور مغادرة الصفحة. تحقق للمتابعة.",
        }),
        ("MgmtUnlock", new[]
        {
            "解锁", "解鎖", "Unlock", "Unlock", "ロック解除", "Разблокировать", "Desbloquear",
            "잠금 해제", "Déverrouiller", "Entsperren", "Sblocca", "Desbloquear", "Mở khóa",
            "ปลดล็อก", "Buka kunci", "Odblokuj", "Kilidi aç", "إلغاء القفل",
        }),
        ("MgmtLockNow", new[]
        {
            "立即锁定", "立即鎖定", "Lock now", "Lock now", "今すぐロック",
            "Заблокировать", "Bloquear ahora", "지금 잠그기", "Verrouiller",
            "Jetzt sperren", "Blocca ora", "Bloquear agora", "Khóa ngay",
            "ล็อกทันที", "Kunci sekarang", "Zablokuj", "Şimdi kilitle", "اقفل الآن",
        }),
        ("PwdSet", new[]
        {
            "密码保护设置", "密碼保護設定", "Password protection", "Password protection",
            "パスワード保護", "Защита паролем", "Protección con contraseña", "암호 보호",
            "Protection par mot de passe", "Kennwortschutz", "Protezione con password",
            "Proteção por senha", "Bảo vệ bằng mật khẩu", "การป้องกันด้วยรหัสผ่าน",
            "Perlindungan kata sandi", "Ochrona hasłem", "Parola koruması",
            "حماية بكلمة مرور",
        }),
        ("Limits", new[]
        {
            "限制策略", "限制策略", "Lockout policy", "Lockout policy",
            "制限ポリシー", "Политика блокировки", "Directiva de bloqueo", "제한 정책",
            "Stratégie de verrouillage", "Sperrrichtlinie", "Criterio di blocco",
            "Política de bloqueio", "Chính sách giới hạn", "นโยบายการจำกัด",
            "Kebijakan pembatasan", "Zasady blokady", "Kısıtlama ilkesi",
            "سياسة القيود",
        }),
        ("UserAuth", new[]
        {
            "用户认证方式", "使用者驗證方式", "User authentication", "User authentication",
            "ユーザー認証", "Аутентификация пользователя", "Autenticación de usuario",
            "사용자 인증", "Authentification utilisateur", "Benutzerauthentifizierung",
            "Autenticazione utente", "Autenticação de usuário", "Xác thực người dùng",
            "การยืนยันตัวตนผู้ใช้", "Autentikasi pengguna", "Uwierzytelnianie użytkownika",
            "Kullanıcı kimlik doğrulaması", "مصادقة المستخدم",
        }),
        ("UserAuthDesc", new[]
        {
            "设置用户授权等级的认证方式。", "設定使用者授權等級的驗證方式。",
            "Set how the user authorization level is proven.",
            "Set how the user authorization level is proven.",
            "ユーザー権限レベルの認証方法を設定します。",
            "Способы подтверждения уровня «пользователь».",
            "Cómo se demuestra el nivel de usuario.",
            "사용자 권한 수준을 증명하는 방법을 설정합니다.",
            "Mode de preuve du niveau utilisateur.",
            "Wie die Benutzerstufe nachgewiesen wird.",
            "Come si prova il livello utente.",
            "Como o nível de usuário é comprovado.",
            "Cách chứng minh cấp người dùng.",
            "วิธีการยืนยันระดับผู้ใช้",
            "Cara tingkat pengguna dibuktikan.",
            "Jak potwierdzany jest poziom użytkownika.",
            "Kullanıcı düzeyinin nasıl kanıtlanacağı.",
            "كيفية إثبات مستوى المستخدم.",
        }),
        ("AdminAuth", new[]
        {
            "管理员认证方式", "管理員驗證方式", "Administrator authentication",
            "Administrator authentication", "管理者認証", "Аутентификация администратора",
            "Autenticación de administrador", "관리자 인증", "Authentification administrateur",
            "Administratorauthentifizierung", "Autenticazione amministratore",
            "Autenticação de administrador", "Xác thực quản trị viên",
            "การยืนยันตัวตนผู้ดูแลระบบ", "Autentikasi administrator",
            "Uwierzytelnianie administratora", "Yönetici kimlik doğrulaması",
            "مصادقة المسؤول",
        }),
        ("AdminAuthDesc", new[]
        {
            "设置管理员授权等级的认证方式。", "設定管理員授權等級的驗證方式。",
            "Set how the administrator authorization level is proven.",
            "Set how the administrator authorization level is proven.",
            "管理者権限レベルの認証方法を設定します。",
            "Способы подтверждения уровня «администратор».",
            "Cómo se demuestra el nivel de administrador.",
            "관리자 권한 수준을 증명하는 방법을 설정합니다.",
            "Mode de preuve du niveau administrateur.",
            "Wie die Administratorenstufe nachgewiesen wird.",
            "Come si prova il livello amministratore.",
            "Como o nível de administrador é comprovado.",
            "Cách chứng minh cấp quản trị viên.",
            "วิธีการยืนยันระดับผู้ดูแลระบบ",
            "Cara tingkat administrator dibuktikan.",
            "Jak potwierdzany jest poziom administratora.",
            "Yönetici düzeyinin nasıl kanıtlanacağı.",
            "كيفية إثبات مستوى المسؤول.",
        }),
        ("Policy", new[]
        {
            "编辑授权设置", "編輯授權設定", "Edit authorization", "Edit authorization",
            "承認設定を編集", "Настройка авторизации", "Editar autorización",
            "권한 설정 편집", "Modifier l'autorisation", "Autorisierung bearbeiten",
            "Modifica autorizzazione", "Editar autorização", "Chỉnh sửa phân quyền",
            "แก้ไขการอนุญาต", "Edit otorisasi", "Edytuj autoryzację",
            "Yetkilendirmeyi düzenle", "تعديل التفويض",
        }),
        ("PolicyDesc", new[]
        {
            "为每个操作指定所需的授权等级。", "為每個操作指定所需的授權等級。",
            "Choose the level each action requires.", "Choose the level each action requires.",
            "操作ごとに必要な権限レベルを指定します。",
            "Уровень, необходимый для каждого действия.",
            "Nivel requerido para cada acción.",
            "각 작업에 필요한 권한 수준을 지정합니다.",
            "Niveau requis pour chaque action.",
            "Erforderliche Stufe je Aktion.",
            "Livello richiesto per ogni azione.",
            "Nível exigido por ação.",
            "Cấp cần thiết cho mỗi thao tác.",
            "ระดับที่ต้องใช้ในแต่ละการกระทำ",
            "Tingkat yang diperlukan tiap tindakan.",
            "Poziom wymagany dla każdej czynności.",
            "Her işlem için gereken düzey.",
            "المستوى المطلوب لكل إجراء.",
        }),
        ("Add", new[]
        {
            "添加", "新增", "Add", "Add", "追加", "Добавить", "Agregar", "추가",
            "Ajouter", "Hinzufügen", "Aggiungi", "Adicionar", "Thêm", "เพิ่ม",
            "Tambah", "Dodaj", "Ekle", "إضافة",
        }),
        ("Edit", new[]
        {
            "编辑", "編輯", "Edit", "Edit", "編集", "Изменить", "Editar", "편집",
            "Modifier", "Bearbeiten", "Modifica", "Editar", "Sửa", "แก้ไข",
            "Edit", "Edytuj", "Düzenle", "تعديل",
        }),
        ("Clear", new[]
        {
            "清除", "清除", "Clear", "Clear", "クリア", "Очистить", "Borrar",
            "지우기", "Effacer", "Löschen", "Cancella", "Limpar", "Xóa", "ล้าง",
            "Hapus", "Wyczyść", "Temizle", "مسح",
        }),
        ("LvNone", new[]
        {
            "无需认证", "無需驗證", "No authentication", "No authentication", "認証不要",
            "Без аутентификации", "Sin autenticación", "인증 안 함", "Aucune", "Keine",
            "Nessuna", "Nenhuma", "Không cần", "ไม่ต้องยืนยัน", "Tanpa autentikasi",
            "Brak", "Yok", "دون مصادقة",
        }),
        ("LvUser", new[]
        {
            "用户", "使用者", "User", "User", "ユーザー", "Пользователь", "Usuario",
            "사용자", "Utilisateur", "Benutzer", "Utente", "Usuário", "Người dùng",
            "ผู้ใช้", "Pengguna", "Użytkownik", "Kullanıcı", "مستخدم",
        }),
        ("LvAdmin", new[]
        {
            "管理员", "管理員", "Administrator", "Administrator", "管理者", "Администратор",
            "Administrador", "관리자", "Administrateur", "Administrator", "Amministratore",
            "Administrador", "Quản trị viên", "ผู้ดูแลระบบ", "Administrator",
            "Administrator", "Yönetici", "مسؤول",
        }),
        ("M_Pwd", new[]
        {
            "密码", "密碼", "Password", "Password", "パスワード", "Пароль", "Contraseña",
            "암호", "Mot de passe", "Kennwort", "Password", "Senha", "Mật khẩu",
            "รหัสผ่าน", "Kata sandi", "Hasło", "Parola", "كلمة مرور",
        }),
        ("M_Usb", new[]
        {
            "U 盘密钥", "U 碟金鑰", "USB key", "USB key", "USB キー", "USB-ключ",
            "Llave USB", "USB 키", "Clé USB", "USB-Schlüssel", "Chiave USB",
            "Chave USB", "Khóa USB", "คีย์ USB", "Kunci USB", "Klucz USB",
            "USB anahtarı", "مفتاح USB",
        }),
        ("M_Hello", new[]
        {
            "Windows Hello", "Windows Hello", "Windows Hello", "Windows Hello",
            "Windows Hello", "Windows Hello", "Windows Hello", "Windows Hello",
            "Windows Hello", "Windows Hello", "Windows Hello", "Windows Hello",
            "Windows Hello", "Windows Hello", "Windows Hello", "Windows Hello",
            "Windows Hello", "Windows Hello",
        }),
        ("NotSet", new[]
        {
            "未设置", "未設定", "Not set", "Not set", "未設定", "Не задано",
            "Sin configurar", "설정 안 됨", "Non défini", "Nicht festgelegt",
            "Non impostato", "Não definido", "Chưa đặt", "ยังไม่ตั้งค่า",
            "Belum diatur", "Nie ustawiono", "Ayarlanmadı", "غير محدد",
        }),
        // The mirror of NotSet, for a row whose value is a state and not the
        // name of the thing the row already says in its header: "Password
        // protection · Password" told the reader nothing.
        ("Set", new[]
        {
            "已设置", "已設定", "Set", "Set", "設定済み", "Задан", "Configurada",
            "설정됨", "Défini", "Festgelegt", "Impostata", "Definida", "Đã đặt",
            "ตั้งค่าแล้ว", "Sudah diatur", "Ustawione", "Ayarlı", "محدّد",
        }),
        ("PwdTitle", new[]
        {
            "密码保护", "密碼保護", "Password protection", "Password protection",
            "パスワード保護", "Защита паролем", "Protección con contraseña", "암호 보호",
            "Protection par mot de passe", "Kennwortschutz", "Protezione con password",
            "Proteção por senha", "Bảo vệ bằng mật khẩu", "การป้องกันด้วยรหัสผ่าน",
            "Perlindungan kata sandi", "Ochrona hasłem", "Parola koruması",
            "حماية بكلمة مرور",
        }),
        ("PwdCur", new[]
        {
            "当前密码", "目前密碼", "Current password", "Current password",
            "現在のパスワード", "Текущий пароль", "Contraseña actual", "현재 암호",
            "Mot de passe actuel", "Aktuelles Kennwort", "Password attuale", "Senha atual",
            "Mật khẩu hiện tại", "รหัสผ่านปัจจุบัน", "Kata sandi saat ini",
            "Bieżące hasło", "Geçerli parola", "كلمة المرور الحالية",
        }),
        ("PwdNew", new[]
        {
            "新密码", "新密碼", "New password", "New password", "新しいパスワード",
            "Новый пароль", "Nueva contraseña", "새 암호", "Nouveau mot de passe",
            "Neues Kennwort", "Nuova password", "Nova senha", "Mật khẩu mới",
            "รหัสผ่านใหม่", "Kata sandi baru", "Nowe hasło", "Yeni parola",
            "كلمة المرور الجديدة",
        }),
        ("PwdConfirm", new[]
        {
            "确认新密码", "確認新密碼", "Confirm new password", "Confirm new password",
            "新しいパスワードの確認", "Подтвердите новый пароль", "Confirmar contraseña",
            "새 암호 확인", "Confirmer le mot de passe", "Neues Kennwort bestätigen",
            "Conferma password", "Confirmar senha", "Xác nhận mật khẩu mới",
            "ยืนยันรหัสผ่านใหม่", "Konfirmasi kata sandi baru", "Potwierdź hasło",
            "Yeni parolayı onayla", "تأكيد كلمة المرور",
        }),
        ("PwdMismatch", new[]
        {
            "两次输入的密码不一致。", "兩次輸入的密碼不一致。", "The passwords do not match.",
            "The passwords do not match.", "パスワードが一致しません。", "Пароли не совпадают.",
            "Las contraseñas no coinciden.", "암호가 일치하지 않습니다.",
            "Les mots de passe ne correspondent pas.",
            "Die Kennwörter stimmen nicht überein.", "Le password non coincidono.",
            "As senhas não coincidem.", "Mật khẩu không khớp.", "รหัสผ่านไม่ตรงกัน",
            "Kata sandi tidak cocok.", "Hasła nie są zgodne.", "Parolalar eşleşmiyor.",
            "كلمتا المرور غير متطابقتين.",
        }),
        ("PwdRequired", new[]
        {
            "密码至少需要 4 个字符。", "密碼至少需要 4 個字元。", "Use at least 4 characters.",
            "Use at least 4 characters.", "4 文字以上にしてください。", "Не менее 4 символов.",
            "Use al menos 4 caracteres.", "4자 이상 입력하세요.",
            "Utilisez au moins 4 caractères.", "Mindestens 4 Zeichen.", "Almeno 4 caratteri.",
            "Use pelo menos 4 caracteres.", "Dùng ít nhất 4 ký tự.", "ใช้อย่างน้อย 4 ตัวอักษร",
            "Minimal 4 karakter.", "Użyj co najmniej 4 znaków.", "En az 4 karakter kullanın.",
            "استخدم 4 أحرف على الأقل.",
        }),
        ("PwdWrong", new[]
        {
            "密码不正确。", "密碼不正確。", "Incorrect password.", "Incorrect password.",
            "パスワードが正しくありません。", "Неверный пароль.", "Contraseña incorrecta.",
            "암호가 올바르지 않습니다.", "Mot de passe incorrect.", "Falsches Kennwort.",
            "Password errata.", "Senha incorreta.", "Mật khẩu không đúng.",
            "รหัสผ่านไม่ถูกต้อง", "Kata sandi salah.", "Nieprawidłowe hasło.",
            "Parola yanlış.", "كلمة المرور غير صحيحة.",
        }),
        ("PwdSaved", new[]
        {
            "密码已更新。", "密碼已更新。", "Password updated.", "Password updated.",
            "パスワードを更新しました。", "Пароль обновлён.", "Contraseña actualizada.",
            "암호가 업데이트되었습니다.", "Mot de passe mis à jour.", "Kennwort aktualisiert.",
            "Password aggiornata.", "Senha atualizada.", "Đã cập nhật mật khẩu.",
            "อัปเดตรหัสผ่านแล้ว", "Kata sandi diperbarui.", "Hasło zaktualizowane.",
            "Parola güncellendi.", "تم تحديث كلمة المرور.",
        }),
        ("PwdRemove", new[]
        {
            "移除密码", "移除密碼", "Remove password", "Remove password",
            "パスワードを削除", "Удалить пароль", "Quitar contraseña", "암호 제거",
            "Supprimer le mot de passe", "Kennwort entfernen", "Rimuovi password",
            "Remover senha", "Xóa mật khẩu", "ลบรหัสผ่าน", "Hapus kata sandi",
            "Usuń hasło", "Parolayı kaldır", "إزالة كلمة المرور",
        }),
        ("PwdNeedSet", new[]
        {
            "请先设置密码，再启用「密码」认证。", "請先設定密碼，再啟用「密碼」驗證。",
            "Set a password before enabling password authentication.",
            "Set a password before enabling password authentication.",
            "パスワード認証を有効にする前にパスワードを設定してください。",
            "Сначала задайте пароль, затем включите этот способ.",
            "Defina una contraseña antes de activar este método.",
            "암호 인증을 켜기 전에 암호를 설정하세요.",
            "Définissez un mot de passe avant d'activer cette méthode.",
            "Legen Sie zuerst ein Kennwort fest.",
            "Imposta prima una password.", "Defina uma senha primeiro.",
            "Hãy đặt mật khẩu trước.", "ตั้งรหัสผ่านก่อนเปิดใช้งาน",
            "Atur kata sandi terlebih dahulu.", "Najpierw ustaw hasło.",
            "Önce bir parola belirleyin.", "عيّن كلمة مرور أولًا.",
        }),
        ("LimitsTries", new[]
        {
            "允许失败次数", "允許失敗次數", "Failed attempts allowed", "Failed attempts allowed",
            "許容失敗回数", "Допустимо ошибок", "Intentos permitidos", "허용 실패 횟수",
            "Tentatives autorisées", "Erlaubte Fehlversuche", "Tentativi consentiti",
            "Tentativas permitidas", "Số lần sai cho phép", "จำนวนครั้งที่ผิดได้",
            "Percobaan gagal", "Dozwolone próby", "İzin verilen deneme",
            "المحاولات المسموحة",
        }),
        ("LimitsLock", new[]
        {
            "锁定时长（分钟）", "鎖定時長（分鐘）", "Lockout duration (minutes)",
            "Lockout duration (minutes)", "ロック時間（分）", "Длительность блокировки (мин)",
            "Duración del bloqueo (min)", "잠금 시간(분)", "Durée du verrouillage (min)",
            "Sperrdauer (Minuten)", "Durata blocco (min)", "Duração do bloqueio (min)",
            "Thời gian khóa (phút)", "ระยะเวลาล็อก (นาที)", "Durasi kunci (menit)",
            "Czas blokady (min)", "Kilit süresi (dk)", "مدة القفل (دقائق)",
        }),
        ("LimitsSummaryForever", new[]
        {
            "失败 {0} 次 · 永久停用", "失敗 {0} 次 · 永久停用",
            "{0} attempts · permanently disabled", "{0} attempts · permanently disabled",
            "失敗 {0} 回 · 完全に無効化", "{0} попыток · полное отключение",
            "{0} intentos · desactivación permanente", "실패 {0}회 · 영구 비활성화",
            "{0} tentatives · désactivation permanente", "{0} Versuche · dauerhaft deaktiviert",
            "{0} tentativi · disattivazione permanente", "{0} tentativas · desativação permanente",
            "{0} lần · vô hiệu hóa vĩnh viễn", "ผิด {0} ครั้ง · ปิดใช้งานถาวร",
            "{0} percobaan · nonaktif permanen", "{0} prób · trwałe wyłączenie",
            "{0} deneme · kalıcı olarak devre dışı", "{0} محاولات · تعطيل دائم",
        }),
        ("LimitsSummary", new[]
        {
            "失败 {0} 次后锁定 {1} 分钟",
            "失敗 {0} 次後鎖定 {1} 分鐘",
            "{0} attempts, then a {1} min lockout",
            "{0} attempts, then a {1} min lockout",
            "{0} 回失敗で {1} 分ロック",
            "{0} попыток, затем блокировка {1} мин",
            "{0} intentos y luego bloqueo de {1} min",
            "{0}회 실패 후 {1}분 잠금",
            "{0} tentatives, puis verrou de {1} min",
            "{0} Versuche, dann {1} Min. Sperre",
            "{0} tentativi, poi blocco di {1} min",
            "{0} tentativas e bloqueio de {1} min",
            "{0} lần rồi khóa {1} phút",
            "ผิด {0} ครั้ง แล้วล็อก {1} นาที",
            "{0} percobaan lalu kunci {1} mnt",
            "{0} prób, potem blokada {1} min",
            "{0} deneme, sonra {1} dk kilit",
            "{0} محاولات ثم قفل {1} دقيقة",
        }),
        ("LimitsZero", new[]
        {
            "0 表示不限制", "0 表示不限制", "0 means unlimited", "0 means unlimited",
            "0 は無制限", "0 — без ограничений", "0 significa sin límite",
            "0은 무제한", "0 signifie illimité", "0 bedeutet unbegrenzt",
            "0 significa illimitato", "0 significa ilimitado", "0 là không giới hạn",
            "0 หมายถึงไม่จำกัด", "0 berarti tanpa batas", "0 oznacza brak limitu",
            "0 sınırsız demektir", "0 يعني بلا حد",
        }),
        ("Opt_Unlimited", new[]
        {
            "不限制", "不限制", "No limit", "No limit", "制限なし", "Без ограничения",
            "Sin límite", "제한 없음", "Sans limite", "Kein Limit", "Nessun limite",
            "Sem limite", "Không giới hạn", "ไม่จำกัด", "Tanpa batas", "Bez limitu",
            "Sınır yok", "بلا حد",
        }),
        ("Opt_Forever", new[]
        {
            "永久停用", "永久停用", "Permanently disabled", "Permanently disabled",
            "完全に無効化", "Полное отключение", "Desactivación permanente",
            "영구 비활성화", "Désactivation permanente", "Dauerhaft deaktiviert",
            "Disattivazione permanente", "Desativação permanente",
            "Vô hiệu hóa vĩnh viễn", "ปิดใช้งานถาวร", "Nonaktif permanen",
            "Trwałe wyłączenie", "Kalıcı olarak devre dışı", "تعطيل دائم",
        }),
        ("Quiet", new[]
        {
            "停用时段", "停用時段", "Quiet hours", "Quiet hours", "停止時間帯",
            "Время отключения", "Horario de desactivación", "중지 시간대",
            "Heures de désactivation", "Ruhezeiten", "Orari di disattivazione",
            "Horário de desativação", "Khung giờ vô hiệu hóa", "ช่วงเวลาปิดใช้งาน",
            "Jam nonaktif", "Godziny wyłączenia", "Devre dışı saatleri",
            "ساعات التعطيل",
        }),
        ("QuietDesc", new[]
        {
            "每天在指定的时间范围内停用控制台。", "每天在指定的時間範圍內停用主控台。",
            "Disable the console inside a daily time range.",
            "Disable the console inside a daily time range.",
            "毎日指定した時間帯にコンソールを停止します。",
            "Отключать консоль в заданном ежедневном интервале.",
            "Desactiva la consola dentro de un intervalo diario.",
            "매일 지정한 시간대에 콘솔을 중지합니다.",
            "Désactive la console dans une plage horaire quotidienne.",
            "Deaktiviert die Konsole in einem täglichen Zeitfenster.",
            "Disattiva la console in un intervallo giornaliero.",
            "Desativa o console dentro de um intervalo diário.",
            "Vô hiệu hóa bảng điều khiển trong khung giờ hằng ngày.",
            "ปิดใช้งานคอนโซลในช่วงเวลาที่กำหนดในแต่ละวัน",
            "Nonaktifkan konsol dalam rentang waktu harian.",
            "Wyłącza konsolę w codziennym przedziale czasowym.",
            "Konsolu günlük bir zaman aralığında devre dışı bırakır.",
            "تعطيل لوحة التحكم خلال نطاق زمني يومي.",
        }),
        ("QuietEnable", new[]
        {
            "启用停用时段", "啟用停用時段", "Enable quiet hours", "Enable quiet hours",
            "停止時間帯を有効にする", "Включить время отключения",
            "Activar el horario de desactivación", "중지 시간대 사용",
            "Activer les heures de désactivation", "Ruhezeiten aktivieren",
            "Attiva gli orari di disattivazione", "Ativar o horário de desativação",
            "Bật khung giờ vô hiệu hóa", "เปิดใช้ช่วงเวลาปิดใช้งาน",
            "Aktifkan jam nonaktif", "Włącz godziny wyłączenia",
            "Devre dışı saatlerini etkinleştir", "تفعيل ساعات التعطيل",
        }),
        ("QuietStart", new[]
        {
            "开始时间", "開始時間", "Start time", "Start time", "開始時刻", "Время начала",
            "Hora de inicio", "시작 시간", "Heure de début", "Startzeit", "Ora di inizio",
            "Hora de início", "Giờ bắt đầu", "เวลาเริ่ม", "Waktu mulai",
            "Godzina rozpoczęcia", "Başlangıç saati", "وقت البدء",
        }),
        ("QuietEnd", new[]
        {
            "结束时间", "結束時間", "End time", "End time", "終了時刻", "Время окончания",
            "Hora de fin", "종료 시간", "Heure de fin", "Endzeit", "Ora di fine",
            "Hora de término", "Giờ kết thúc", "เวลาสิ้นสุด", "Waktu selesai",
            "Godzina zakończenia", "Bitiş saati", "وقت الانتهاء",
        }),
        ("QuietSummary", new[]
        {
            "每天 {0} 停用", "每天 {0} 停用", "Disabled daily {0}", "Disabled daily {0}",
            "毎日 {0} に停止", "Ежедневно {0} отключено", "Desactivado a diario {0}",
            "매일 {0} 중지", "Désactivé chaque jour {0}", "Täglich {0} deaktiviert",
            "Disattivato ogni giorno {0}", "Desativado diariamente {0}",
            "Vô hiệu hóa hằng ngày {0}", "ปิดใช้งานทุกวัน {0}",
            "Dinonaktifkan setiap hari {0}", "Codziennie wyłączone {0}",
            "Her gün {0} devre dışı", "معطّل يوميًا {0}",
        }),
        ("QuietNote", new[]
        {
            "停用期间控制台保持锁定，管理员可在停用屏幕上提前结束当天的停用。",
            "停用期間主控台保持鎖定，管理員可在停用畫面上提前結束當天的停用。",
            "The console stays locked for the whole window; an administrator can end today's window early from the screen itself.",
            "The console stays locked for the whole window; an administrator can end today's window early from the screen itself.",
            "停止時間帯の間コンソールはロックされます。管理者は停止画面から当日分を早期終了できます。",
            "На всё время окна консоль остаётся заблокированной; администратор может завершить сегодняшнее окно прямо с экрана.",
            "La consola permanece bloqueada durante todo el intervalo; un administrador puede terminar el de hoy desde la propia pantalla.",
            "중지 시간대 동안 콘솔은 잠겨 있습니다. 관리자는 화면에서 오늘의 중지 시간을 조기에 끝낼 수 있습니다.",
            "La console reste verrouillée pendant toute la plage ; un administrateur peut terminer celle du jour depuis l'écran.",
            "Die Konsole bleibt über das ganze Zeitfenster gesperrt; ein Administrator kann das heutige Fenster direkt am Bildschirm beenden.",
            "La console resta bloccata per tutto l'intervallo; un amministratore può terminare quello odierno dalla schermata.",
            "O console fica bloqueado durante todo o intervalo; um administrador pode encerrar o de hoje na própria tela.",
            "Bảng điều khiển bị khóa suốt khung giờ; quản trị viên có thể kết thúc sớm khung giờ hôm nay ngay trên màn hình.",
            "คอนโซลจะถูกล็อกตลอดช่วงเวลา ผู้ดูแลระบบสามารถสิ้นสุดช่วงของวันนี้ได้จากหน้าจอ",
            "Konsol terkunci selama rentang waktu; administrator dapat mengakhiri rentang hari ini dari layar.",
            "Konsola pozostaje zablokowana przez cały przedział; administrator może zakończyć dzisiejszy przedział z poziomu ekranu.",
            "Konsol bu aralık boyunca kilitli kalır; yönetici bugünkü aralığı doğrudan ekrandan bitirebilir.",
            "تبقى لوحة التحكم مقفلة طوال الفترة؛ يمكن للمسؤول إنهاء فترة اليوم من الشاشة نفسها.",
        }),
        // The permanent screen is one sentence and nothing else. It used to be a
        // generic headline with a second line explaining the "only a recovery
        // drive" rule, which is exactly the kind of explanatory second sentence
        // that reads as an error dialog. The way out is a button on the screen,
        // not a sentence in the body.
        ("LockTitleForever", new[]
        {
            "此 Windows PC 已永久停用",
            "此 Windows PC 已永久停用",
            "This Windows PC has been permanently disabled",
            "This Windows PC has been permanently disabled",
            "この Windows PC は完全に無効化されています",
            "Этот компьютер Windows отключён навсегда",
            "Este equipo Windows está desactivado de forma permanente",
            "이 Windows PC는 영구적으로 비활성화되었습니다",
            "Ce PC Windows est désactivé de façon permanente",
            "Dieser Windows-PC wurde dauerhaft deaktiviert",
            "Questo PC Windows è disattivato in modo permanente",
            "Este PC Windows foi desativado permanentemente",
            "Windows PC này đã bị vô hiệu hóa vĩnh viễn",
            "Windows PC เครื่องนี้ถูกปิดใช้งานอย่างถาวร",
            "Windows PC ini dinonaktifkan secara permanen",
            "Ten komputer z Windows został trwale wyłączony",
            "Bu Windows PC kalıcı olarak devre dışı bırakıldı",
            "تم تعطيل جهاز Windows هذا بشكل دائم",
        }),
        // Forgot the password. The recovery drive already proves the machine is
        // yours — it lifts a lockout — so it may take the password back too.
        ("ForgotPassword", new[]
        {
            "忘记密码", "忘記密碼", "Forgot password", "Forgot password",
            "パスワードを忘れた", "Забыли пароль", "¿Olvidó su contraseña?",
            "암호를 잊으셨나요", "Mot de passe oublié", "Kennwort vergessen",
            "Password dimenticata", "Esqueceu a senha", "Quên mật khẩu",
            "ลืมรหัสผ่าน", "Lupa kata sandi", "Nie pamiętasz hasła",
            "Parolayı unuttum", "نسيت كلمة المرور",
        }),
        ("ResetTitle", new[]
        {
            "用恢复盘重设密码", "用復原磁碟重設密碼",
            "Reset the password with a recovery drive",
            "Reset the password with a recovery drive",
            "回復ドライブでパスワードを再設定",
            "Сбросить пароль диском восстановления",
            "Restablecer la contraseña con un disco de recuperación",
            "복구 드라이브로 암호 재설정",
            "Réinitialiser le mot de passe avec un disque de récupération",
            "Kennwort mit einem Wiederherstellungsdatenträger zurücksetzen",
            "Reimposta la password con un disco di ripristino",
            "Redefinir a senha com um disco de recuperação",
            "Đặt lại mật khẩu bằng ổ khôi phục",
            "ตั้งรหัสผ่านใหม่ด้วยไดรฟ์กู้คืน",
            "Atur ulang kata sandi dengan drive pemulihan",
            "Zresetuj hasło nośnikiem odzyskiwania",
            "Parolayı kurtarma sürücüsüyle sıfırla",
            "إعادة تعيين كلمة المرور بقرص استرداد",
        }),
        ("ResetHint", new[]
        {
            "选一枚插着恢复密钥的 U 盘，然后设置新密码。原来的密码不再需要。",
            "選一枚插著復原金鑰的 U 碟，然後設定新密碼。原本的密碼不再需要。",
            "Pick a drive carrying a recovery key, then set a new password. The old one is no longer needed.",
            "Pick a drive carrying a recovery key, then set a new password. The old one is no longer needed.",
            "回復キーの入ったドライブを選び、新しいパスワードを設定します。以前のパスワードは不要です。",
            "Выберите флешку с ключом восстановления и задайте новый пароль. Старый больше не нужен.",
            "Elija una unidad con clave de recuperación y establezca una contraseña nueva. La anterior ya no hace falta.",
            "복구 키가 든 드라이브를 고른 뒤 새 암호를 설정합니다. 예전 암호는 필요 없습니다.",
            "Choisissez une clé USB contenant une clé de récupération, puis définissez un nouveau mot de passe. L'ancien n'est plus nécessaire.",
            "Wählen Sie einen Datenträger mit Wiederherstellungsschlüssel und legen Sie ein neues Kennwort fest. Das alte wird nicht mehr benötigt.",
            "Scegli un'unità con chiave di ripristino e imposta una nuova password. La precedente non serve più.",
            "Escolha uma unidade com chave de recuperação e defina uma senha nova. A antiga não é mais necessária.",
            "Chọn ổ có khóa khôi phục rồi đặt mật khẩu mới. Mật khẩu cũ không cần nữa.",
            "เลือกไดรฟ์ที่มีคีย์กู้คืน แล้วตั้งรหัสผ่านใหม่ ไม่ต้องใช้รหัสเดิมอีก",
            "Pilih drive berisi kunci pemulihan, lalu atur kata sandi baru. Kata sandi lama tidak diperlukan lagi.",
            "Wybierz nośnik z kluczem odzyskiwania i ustaw nowe hasło. Stare nie będzie już potrzebne.",
            "Kurtarma anahtarı olan bir sürücü seçin ve yeni bir parola belirleyin. Eskisi artık gerekmiyor.",
            "اختر قرصًا يحمل مفتاح استرداد ثم عيّن كلمة مرور جديدة. لن تحتاج القديمة بعد الآن.",
        }),
        ("ResetDrive", new[]
        {
            "选择恢复盘", "選擇復原磁碟", "Recovery drive", "Recovery drive",
            "回復ドライブ", "Диск восстановления", "Disco de recuperación",
            "복구 드라이브", "Disque de récupération", "Wiederherstellungsdatenträger",
            "Disco di ripristino", "Disco de recuperação", "Ổ khôi phục",
            "ไดรฟ์กู้คืน", "Drive pemulihan", "Nośnik odzyskiwania",
            "Kurtarma sürücüsü", "قرص الاسترداد",
        }),
        ("ResetDo", new[]
        {
            "重设密码", "重設密碼", "Reset password", "Reset password",
            "パスワードを再設定", "Сбросить пароль", "Restablecer contraseña",
            "암호 재설정", "Réinitialiser", "Kennwort zurücksetzen",
            "Reimposta password", "Redefinir senha", "Đặt lại mật khẩu",
            "ตั้งรหัสผ่านใหม่", "Atur ulang kata sandi", "Zresetuj hasło",
            "Parolayı sıfırla", "إعادة تعيين كلمة المرور",
        }),
        ("ResetNoKey", new[]
        {
            "这枚盘上没有恢复密钥，换一枚试试。", "這枚碟上沒有復原金鑰，換一枚試試。",
            "This drive carries no recovery key. Try another one.",
            "This drive carries no recovery key. Try another one.",
            "このドライブに回復キーはありません。別のドライブをお試しください。",
            "На этой флешке нет ключа восстановления. Попробуйте другую.",
            "Esta unidad no lleva clave de recuperación. Pruebe con otra.",
            "이 드라이브에는 복구 키가 없습니다. 다른 드라이브를 사용해 보세요.",
            "Cette clé USB ne contient pas de clé de récupération. Essayez-en une autre.",
            "Dieser Datenträger enthält keinen Wiederherstellungsschlüssel. Versuchen Sie einen anderen.",
            "Questa unità non contiene una chiave di ripristino. Provane un'altra.",
            "Esta unidade não tem chave de recuperação. Tente outra.",
            "Ổ này không có khóa khôi phục. Hãy thử ổ khác.",
            "ไดรฟ์นี้ไม่มีคีย์กู้คืน ลองไดรฟ์อื่น",
            "Drive ini tidak berisi kunci pemulihan. Coba yang lain.",
            "Ten nośnik nie ma klucza odzyskiwania. Spróbuj innego.",
            "Bu sürücüde kurtarma anahtarı yok. Başka bir sürücü deneyin.",
            "لا يحتوي هذا القرص على مفتاح استرداد. جرّب قرصًا آخر.",
        }),
        ("ResetDone", new[]
        {
            "密码已重设。", "密碼已重設。", "Password reset.", "Password reset.",
            "パスワードを再設定しました。", "Пароль сброшен.", "Contraseña restablecida.",
            "암호를 재설정했습니다.", "Mot de passe réinitialisé.", "Kennwort zurückgesetzt.",
            "Password reimpostata.", "Senha redefinida.", "Đã đặt lại mật khẩu.",
            "ตั้งรหัสผ่านใหม่แล้ว", "Kata sandi diatur ulang.", "Hasło zresetowane.",
            "Parola sıfırlandı.", "تمت إعادة تعيين كلمة المرور.",
        }),
        // The reset page answers one question under its picker: is the drive
        // on screen actually the master key? Two answers, both short.
        ("RecoveryKeyHere", new[]
        {
            "这枚盘上有恢复密钥，可以继续。", "這枚碟上有復原金鑰，可以繼續。",
            "This drive holds a recovery key. Continue.",
            "This drive holds a recovery key. Continue.",
            "このドライブに回復キーがあります。続行できます。",
            "На этой флешке есть ключ восстановления. Можно продолжать.",
            "Esta unidad tiene clave de recuperación. Puede continuar.",
            "이 드라이브에 복구 키가 있습니다. 계속할 수 있습니다.",
            "Cette clé USB contient une clé de récupération. Vous pouvez continuer.",
            "Dieser Datenträger enthält einen Wiederherstellungsschlüssel. Sie können fortfahren.",
            "Questa unità contiene una chiave di ripristino. Puoi continuare.",
            "Esta unidade tem chave de recuperação. Pode continuar.",
            "Ổ này có khóa khôi phục. Có thể tiếp tục.",
            "ไดรฟ์นี้มีคีย์กู้คืน ดำเนินการต่อได้",
            "Drive ini berisi kunci pemulihan. Lanjutkan.",
            "Ten nośnik ma klucz odzyskiwania. Możesz kontynuować.",
            "Bu sürücüde kurtarma anahtarı var. Devam edebilirsiniz.",
            "هذا القرص يحمل مفتاح استرداد. يمكنك المتابعة.",
        }),
        // A key from another PC is not a key here. Said out loud, because
        // "no recovery key" sends the owner looking for the wrong stick.
        ("RecoveryForeignKey", new[]
        {
            "属于另一台电脑", "屬於另一台電腦",
            "Made on another PC", "Made on another PC",
            "別の PC のもの", "Сделано на другом ПК",
            "Hecha en otro PC", "다른 PC의 키",
            "Faite sur un autre PC", "Auf einem anderen PC erstellt",
            "Creata su un altro PC", "Criada em outro PC",
            "Tạo trên máy khác", "สร้างบนเครื่องอื่น",
            "Dibuat di PC lain", "Utworzona na innym PC",
            "Başka bir PC'de oluşturuldu", "أُنشئ على جهاز آخر",
        }),
        ("RecoveryFailForeign", new[]
        {
            "这枚盘上的恢复密钥是为另一台电脑做的，在这台电脑上打不开。恢复密钥从写下那一刻就只认那一台机器。",
            "這枚碟上的復原金鑰是為另一台電腦做的，在這台電腦上打不開。復原金鑰從寫下那一刻就只認那一台機器。",
            "The recovery key on this drive was made for another PC, and it cannot open this one. A key is bound to the machine that wrote it.",
            "The recovery key on this drive was made for another PC, and it cannot open this one. A key is bound to the machine that wrote it.",
            "このドライブの回復キーは別の PC 用です。この PC では開けません。回復キーは書き込んだ PC に結び付いています。",
            "Ключ на этой флешке сделан для другого ПК и не откроет этот. Ключ привязан к машине, которая его записала.",
            "La clave de esta unidad se creó para otro PC y no puede abrir este. Una clave queda ligada a la máquina que la escribió.",
            "이 드라이브의 복구 키는 다른 PC용이라 이 PC에서는 열리지 않습니다. 복구 키는 기록한 PC에 묶여 있습니다.",
            "La clé de cette clé USB a été créée pour un autre PC et ne peut pas ouvrir celui-ci. Une clé est liée à la machine qui l'a écrite.",
            "Der Schlüssel auf diesem Datenträger wurde für einen anderen PC erstellt und öffnet diesen nicht. Ein Schlüssel ist an den PC gebunden, der ihn geschrieben hat.",
            "La chiave su questa unità è stata creata per un altro PC e non apre questo. Una chiave è legata alla macchina che l'ha scritta.",
            "A chave nesta unidade foi criada para outro PC e não abre este. Uma chave fica ligada à máquina que a gravou.",
            "Khóa trên ổ này được tạo cho máy khác nên không mở được máy này. Khóa gắn với máy đã ghi nó.",
            "คีย์กู้คืนบนไดรฟ์นี้สร้างสำหรับเครื่องอื่น จึงใช้กับเครื่องนี้ไม่ได้ คีย์ผูกกับเครื่องที่เขียนมัน",
            "Kunci di drive ini dibuat untuk PC lain dan tidak bisa membuka PC ini. Kunci terikat pada mesin yang menulisnya.",
            "Klucz na tym nośniku utworzono dla innego PC i nie otworzy tego. Klucz jest związany z maszyną, która go zapisała.",
            "Bu sürücüdeki kurtarma anahtarı başka bir PC için oluşturulmuş ve bunu açamaz. Anahtar, onu yazan makineye bağlıdır.",
            "مفتاح الاسترداد على هذا القرص أُنشئ لجهاز آخر ولا يفتح هذا الجهاز. المفتاح مرتبط بالجهاز الذي كتبه.",
        }),
        ("ResetForeignKey", new[]
        {
            "这枚盘上的恢复密钥属于另一台电脑，这台机器用不了它。",
            "這枚碟上的復原金鑰屬於另一台電腦，這台機器用不了它。",
            "This drive's recovery key belongs to another PC; it cannot be used here.",
            "This drive's recovery key belongs to another PC; it cannot be used here.",
            "このドライブの回復キーは別の PC のものです。この PC では使えません。",
            "Ключ на этой флешке принадлежит другому ПК — здесь он не работает.",
            "La clave de esta unidad pertenece a otro PC; aquí no sirve.",
            "이 드라이브의 복구 키는 다른 PC의 것이라 여기서는 쓸 수 없습니다.",
            "La clé de cette clé USB appartient à un autre PC ; elle ne sert pas ici.",
            "Der Schlüssel auf diesem Datenträger gehört zu einem anderen PC und ist hier nutzlos.",
            "La chiave su questa unità appartiene a un altro PC; qui non serve.",
            "A chave nesta unidade pertence a outro PC; aqui não serve.",
            "Khóa trên ổ này thuộc về máy khác, không dùng được ở đây.",
            "คีย์กู้คืนบนไดรฟ์นี้เป็นของเครื่องอื่น ใช้ที่นี่ไม่ได้",
            "Kunci di drive ini milik PC lain; tidak berlaku di sini.",
            "Klucz na tym nośniku należy do innego PC — tutaj nie zadziała.",
            "Bu sürücüdeki kurtarma anahtarı başka bir PC'ye ait; burada işe yaramaz.",
            "مفتاح الاسترداد على هذا القرص يخص جهازًا آخر ولا يعمل هنا.",
        }),
        // Said where the key is made, not after it fails somewhere else.
        ("RecoveryBoundNotice", new[]
        {
            "这枚钥匙只对这台电脑有效，换一台机器就打不开。",
            "這枚金鑰只對這台電腦有效，換一台機器就打不開。",
            "This key works on this PC only — another machine cannot use it.",
            "This key works on this PC only — another machine cannot use it.",
            "このキーはこの PC でのみ有効です。他の PC では使えません。",
            "Этот ключ работает только на этом ПК — другая машина его не откроет.",
            "Esta clave solo sirve en este PC; otra máquina no puede usarla.",
            "이 키는 이 PC에서만 작동하며 다른 PC에서는 쓸 수 없습니다.",
            "Cette clé ne fonctionne que sur ce PC ; une autre machine ne peut pas l'utiliser.",
            "Dieser Schlüssel gilt nur für diesen PC — ein anderer kann ihn nicht nutzen.",
            "Questa chiave vale solo per questo PC; un'altra macchina non può usarla.",
            "Esta chave só funciona neste PC; outra máquina não pode usá-la.",
            "Khóa này chỉ dùng được trên máy này; máy khác không mở được.",
            "คีย์นี้ใช้ได้กับเครื่องนี้เท่านั้น เครื่องอื่นใช้ไม่ได้",
            "Kunci ini hanya berlaku di PC ini; mesin lain tidak bisa memakainya.",
            "Ten klucz działa tylko na tym PC — inna maszyna go nie użyje.",
            "Bu anahtar yalnızca bu PC'de geçerlidir; başka bir makine kullanamaz.",
            "هذا المفتاح يعمل على هذا الجهاز فقط، ولا تستطيع آلة أخرى استخدامه.",
        }),
        // Nothing in the port yet. The list refreshes by itself, so the line
        // must not send the user looking for a "check" button that is not here.
        ("ResetPlug", new[]
        {
            "把恢复盘插上，这里会自动刷新。", "把復原磁碟插上，這裡會自動重新整理。",
            "Plug the recovery drive in; the list refreshes on its own.",
            "Plug the recovery drive in; the list refreshes on its own.",
            "回復ドライブを挿してください。一覧は自動で更新されます。",
            "Вставьте диск восстановления — список обновится сам.",
            "Conecte el disco de recuperación; la lista se actualiza sola.",
            "복구 드라이브를 연결하세요. 목록은 자동으로 새로 고쳐집니다.",
            "Branchez le disque de récupération ; la liste se met à jour toute seule.",
            "Stecken Sie den Wiederherstellungsdatenträger an; die Liste aktualisiert sich selbst.",
            "Collega il disco di ripristino; l'elenco si aggiorna da solo.",
            "Conecte o disco de recuperação; a lista é atualizada sozinha.",
            "Cắm ổ khôi phục vào; danh sách sẽ tự cập nhật.",
            "เสียบไดรฟ์กู้คืน รายการจะอัปเดตเอง",
            "Pasang drive pemulihan; daftar diperbarui sendiri.",
            "Podłącz nośnik odzyskiwania — lista odświeży się sama.",
            "Kurtarma sürücüsünü takın; liste kendiliğinden yenilenir.",
            "أدخل قرص الاسترداد؛ ستُحدَّث القائمة تلقائيًا.",
        }),
        ("LockQuietBody", new[]
        {
            "当前处于停用时段，控制台暂不可用。",
            "目前處於停用時段，主控台暫時無法使用。",
            "The console is disabled during this scheduled window.",
            "The console is disabled during this scheduled window.",
            "現在は停止時間帯のため、コンソールは使用できません。",
            "Консоль отключена в это запланированное время.",
            "La consola está desactivada durante este intervalo programado.",
            "지금은 중지 시간대이므로 콘솔을 사용할 수 없습니다.",
            "La console est désactivée pendant cette plage horaire.",
            "Die Konsole ist in diesem Zeitfenster deaktiviert.",
            "La console è disattivata in questo intervallo programmato.",
            "O console está desativado neste intervalo programado.",
            "Bảng điều khiển bị vô hiệu hóa trong khung giờ này.",
            "คอนโซลถูกปิดใช้งานในช่วงเวลานี้",
            "Konsol dinonaktifkan selama rentang waktu ini.",
            "Konsola jest wyłączona w tym przedziale czasowym.",
            "Konsol bu zaman aralığında devre dışı.",
            "لوحة التحكم معطّلة خلال هذه الفترة المجدولة.",
        }),
        ("LockAdminUnlock", new[]
        {
            "管理员解锁", "管理員解鎖", "Unlock as administrator", "Unlock as administrator",
            "管理者として解除", "Разблокировать как администратор",
            "Desbloquear como administrador", "관리자로 잠금 해제",
            "Déverrouiller en administrateur", "Als Administrator entsperren",
            "Sblocca come amministratore", "Desbloquear como administrador",
            "Mở khóa với quyền quản trị", "ปลดล็อกในฐานะผู้ดูแลระบบ",
            "Buka sebagai administrator", "Odblokuj jako administrator",
            "Yönetici olarak aç", "إلغاء القفل كمسؤول",
        }),
        ("AuthMethodPick", new[]
        {
            "验证方式", "驗證方式", "Method", "Method", "認証方法", "Способ",
            "Método", "방법", "Méthode", "Methode", "Metodo", "Método",
            "Phương thức", "วิธี", "Metode", "Metoda", "Yöntem", "الطريقة",
        }),
        ("AuthWindowHint", new[]
        {
            "请输入密码完成验证。密码不会被复制或粘贴到其他位置。",
            "請輸入密碼完成驗證。密碼不會被複製或貼到其他位置。",
            "Type the password to continue. It cannot be copied or pasted anywhere.",
            "Type the password to continue. It cannot be copied or pasted anywhere.",
            "パスワードを入力してください。コピーや貼り付けはできません。",
            "Введите пароль. Скопировать или вставить его нельзя.",
            "Escribe la contraseña. No se puede copiar ni pegar.",
            "암호를 입력하세요. 복사하거나 붙여넣을 수 없습니다.",
            "Saisissez le mot de passe. Il ne peut être ni copié ni collé.",
            "Kennwort eingeben. Es lässt sich weder kopieren noch einfügen.",
            "Digita la password. Non può essere copiata né incollata.",
            "Digite a senha. Ela não pode ser copiada nem colada.",
            "Nhập mật khẩu. Mật khẩu không thể sao chép hay dán.",
            "กรอกรหัสผ่าน ไม่สามารถคัดลอกหรือวางได้",
            "Masukkan kata sandi. Tidak dapat disalin atau ditempel.",
            "Wpisz hasło. Nie można go skopiować ani wkleić.",
            "Parolayı girin. Kopyalanamaz veya yapıştırılamaz.",
            "أدخل كلمة المرور. لا يمكن نسخها أو لصقها.",
        }),
        ("Recovery", new[]
        {
            "恢复盘", "復原磁碟", "Recovery drive", "Recovery drive",
            "回復ドライブ", "Диск восстановления", "Unidad de recuperación",
            "복구 드라이브", "Lecteur de récupération", "Wiederherstellungslaufwerk",
            "Unità di ripristino", "Unidade de recuperação", "Ổ đĩa khôi phục",
            "ไดรฟ์กู้คืน", "Drive pemulihan", "Dysk odzyskiwania",
            "Kurtarma sürücüsü", "محرك الاسترداد",
        }),
        ("RecoveryDesc", new[]
        {
            "创建一枚可在任意电脑上解除停用的 U 盘。只会在根目录写入一个隐藏的加密文件。", "建立一支可在任何電腦上解除停用的 USB 磁碟。只會在根目錄寫入一個隱藏的加密檔案。", "Create a USB drive that lifts a lockout on any PC. It writes one hidden, encrypted file to the root.",
            "Create a USB drive that lifts a lockout on any PC. It writes one hidden, encrypted file to the root.", "どの PC でも停止を解除できる USB ドライブを作成します。ルートに隠し暗号化ファイルを 1 つ書き込むだけです。", "Создайте USB-диск, снимающий блокировку на любом ПК: в корень пишется один скрытый зашифрованный файл.",
            "Crea una unidad USB que quite el bloqueo en cualquier PC: solo escribe un archivo cifrado y oculto en la raíz.", "어느 PC에서든 잠금을 해제할 수 있는 USB 드라이브를 만듭니다. 루트에 숨김 암호화 파일 하나만 기록합니다.", "Créez une clé USB qui lève le verrouillage sur n'importe quel PC : un seul fichier chiffré et masqué est écrit à la racine.",
            "Erstellt einen USB-Stick, der eine Sperre an jedem PC aufhebt — nur eine versteckte, verschlüsselte Datei im Stammverzeichnis.", "Crea un'unità USB che rimuove il blocco su qualsiasi PC: scrive un solo file nascosto e cifrato nella radice.", "Crie uma unidade USB que remova o bloqueio em qualquer PC: grava apenas um arquivo oculto e cifrado na raiz.",
            "Tạo USB có thể mở khóa trên bất kỳ PC nào: chỉ ghi một tệp mã hóa ẩn ở thư mục gốc.", "สร้างไดรฟ์ USB ที่ปลดล็อกได้บนทุกเครื่อง โดยเขียนไฟล์เข้ารหัสซ่อนไว้หนึ่งไฟล์ที่รากไดรฟ์", "Buat drive USB yang membuka kunci di PC mana pun: hanya menulis satu file terenkripsi tersembunyi di root.",
            "Utwórz dysk USB, który zdejmie blokadę na dowolnym PC — zapisuje jeden ukryty, zaszyfrowany plik w katalogu głównym.", "Her PC'de kilidi açan bir USB sürücü oluşturun: kök dizine yalnızca bir gizli, şifreli dosya yazar.", "أنشئ محرك USB يزيل القفل على أي جهاز: يكتب ملفًا واحدًا مخفيًا ومشفّرًا في الجذر.",
        }),
        ("RecoveryNone", new[]
        {
            "未创建", "未建立", "Not created", "Not created", "未作成", "Не создан",
            "No creada", "만들지 않음", "Non créé", "Nicht erstellt", "Non creata",
            "Não criada", "Chưa tạo", "ยังไม่ได้สร้าง", "Belum dibuat", "Nie utworzono",
            "Oluşturulmadı", "لم يُنشأ",
        }),
        ("RecoveryReady", new[]
        {
            "已就绪", "已就緒", "Ready", "Ready", "準備完了", "Готов", "Lista",
            "준비됨", "Prêt", "Bereit", "Pronta", "Pronta", "Sẵn sàng", "พร้อม",
            "Siap", "Gotowy", "Hazır", "جاهز",
        }),
        ("RecoveryMadeOnly", new[]
        {
            "已创建 · 未插入", "已建立 · 未插入", "Made · not attached", "Made · not attached",
            "作成済み · 未接続", "Создан · не подключён", "Creada · no conectada",
            "만들어짐 · 연결 안 됨", "Créé · non connecté", "Erstellt · nicht angeschlossen",
            "Creata · non collegata", "Criada · não conectada", "Đã tạo · chưa cắm",
            "สร้างแล้ว · ยังไม่เสียบ", "Dibuat · belum terpasang", "Utworzono · nie podłączono",
            "Oluşturuldu · takılı değil", "أُنشئ · غير موصول",
        }),
        ("RecoveryMakeTitle", new[]
        {
            "创建恢复盘", "建立復原磁碟", "Create a recovery drive", "Create a recovery drive",
            "回復ドライブを作成", "Создать диск восстановления", "Crear una unidad de recuperación",
            "복구 드라이브 만들기", "Créer un lecteur de récupération",
            "Wiederherstellungslaufwerk erstellen", "Crea un'unità di ripristino",
            "Criar uma unidade de recuperação", "Tạo ổ đĩa khôi phục", "สร้างไดรฟ์กู้คืน",
            "Buat drive pemulihan", "Utwórz dysk odzyskiwania", "Kurtarma sürücüsü oluştur",
            "إنشاء محرك استرداد",
        }),
        ("RecoveryWrite", new[]
        {
            "写入恢复盘", "寫入復原磁碟", "Write to drive", "Write to drive",
            "書き込む", "Записать на диск", "Escribir en la unidad",
            "드라이브에 쓰기", "Écrire sur le lecteur", "Auf Datenträger schreiben",
            "Scrivi sull'unità", "Gravar na unidade", "Ghi vào ổ", "เขียนลงไดรฟ์",
            "Tulis ke drive", "Zapisz na dysku", "Sürücüye yaz", "اكتب على المحرك",
        }),
        ("RecoveryFree", new[]
        {
            "可用 {0} / {1}", "可用 {0} / {1}", "{0} free of {1}", "{0} free of {1}",
            "空き {0} / {1}", "свободно {0} из {1}", "{0} libres de {1}",
            "{0} 사용 가능 / {1}", "{0} libres sur {1}", "{0} frei von {1}",
            "{0} liberi di {1}", "{0} livres de {1}", "trống {0} / {1}",
            "ว่าง {0} / {1}", "{0} kosong dari {1}", "wolne {0} z {1}",
            "{1} içinde {0} boş", "متاح {0} من {1}",
        }),
        ("RecoveryOverwrite", new[]
        {
            "这个盘上已有恢复密钥，写入会替换它。", "這個磁碟上已有復原金鑰，寫入會取代它。",
            "This drive already holds a recovery key. Writing replaces it.",
            "This drive already holds a recovery key. Writing replaces it.",
            "このドライブには既に回復キーがあります。書き込むと置き換わります。",
            "На этом диске уже есть ключ восстановления — запись заменит его.",
            "Esta unidad ya contiene una clave de recuperación: escribir la reemplazará.",
            "이 드라이브에는 이미 복구 키가 있습니다. 쓰면 교체됩니다.",
            "Ce disque contient déjà une clé de récupération : l'écriture la remplacera.",
            "Dieser Datenträger enthält bereits einen Wiederherstellungsschlüssel — Schreiben ersetzt ihn.",
            "Questa unità contiene già una chiave di ripristino: la scrittura la sostituirà.",
            "Esta unidade já tem uma chave de recuperação: gravar vai substituí-la.",
            "Ổ này đã có khóa khôi phục. Ghi sẽ thay thế nó.",
            "ไดรฟ์นี้มีคีย์กู้คืนอยู่แล้ว การเขียนจะแทนที่",
            "Drive ini sudah berisi kunci pemulihan. Menulis akan menggantinya.",
            "Ten dysk ma już klucz odzyskiwania — zapis go zastąpi.",
            "Bu sürücüde zaten kurtarma anahtarı var; yazmak onu değiştirir.",
            "يحتوي هذا المحرك على مفتاح استرداد بالفعل، والكتابة ستستبدله.",
        }),
        // Taking a key off a drive. The warning and its confirmation live in
        // the same dialog as the writing, so the two directions sit together.
        ("RecoveryRemove", new[]
        {
            "移除密钥", "移除金鑰", "Remove key", "Remove key", "キーを削除",
            "Удалить ключ", "Quitar clave", "키 제거", "Retirer la clé",
            "Schlüssel entfernen", "Rimuovi chiave", "Remover chave", "Xóa khóa",
            "ลบคีย์", "Hapus kunci", "Usuń klucz", "Anahtarı kaldır",
            "إزالة المفتاح",
        }),
        ("RecoveryRemoveConfirm", new[]
        {
            "移除后这枚盘不再能解除停用，确定移除吗？", "移除後這枚碟不再能解除停用，確定移除嗎？",
            "This drive will no longer lift a lockout. Remove the key?",
            "This drive will no longer lift a lockout. Remove the key?",
            "このドライブではロック解除できなくなります。削除しますか？",
            "Эта флешка больше не снимет блокировку. Удалить ключ?",
            "Esta unidad ya no podrá desbloquear el equipo. ¿Quitar la clave?",
            "이 드라이브로는 더 이상 잠금을 해제할 수 없습니다. 키를 제거할까요?",
            "Cette clé USB ne pourra plus lever un verrouillage. Retirer la clé ?",
            "Dieser Datenträger kann keine Sperre mehr aufheben. Schlüssel entfernen?",
            "Questa unità non potrà più sbloccare il sistema. Rimuovere la chiave?",
            "Esta unidade não poderá mais liberar um bloqueio. Remover a chave?",
            "Ổ này sẽ không còn gỡ được khóa. Xóa khóa?",
            "ไดรฟ์นี้จะปลดล็อกไม่ได้อีก ต้องการลบคีย์หรือไม่",
            "Drive ini tidak akan bisa membuka kunci lagi. Hapus kunci?",
            "Ten nośnik nie odblokuje już komputera. Usunąć klucz?",
            "Bu sürücü artık kilidi açamaz. Anahtar kaldırılsın mı?",
            "لن يتمكن هذا القرص من إلغاء القفل بعد الآن. إزالة المفتاح؟",
        }),
        ("RecoveryRemoveDo", new[]
        {
            "确认移除", "確認移除", "Remove", "Remove", "削除する", "Удалить",
            "Quitar", "제거", "Retirer", "Entfernen", "Rimuovi", "Remover",
            "Xóa", "ลบ", "Hapus", "Usuń", "Kaldır", "إزالة",
        }),
        // Not "Cancel": the dialog already has one of those, and two buttons
        // saying 取消 two lines apart is a coin toss for the reader. This one
        // answers the question that was just asked.
        ("RecoveryRemoveKeep", new[]
        {
            "不移除", "不移除", "Keep key", "Keep key", "削除しない", "Оставить ключ",
            "Mantener clave", "키 유지", "Garder la clé", "Schlüssel behalten",
            "Mantieni chiave", "Manter chave", "Giữ khóa", "เก็บคีย์ไว้",
            "Pertahankan kunci", "Zostaw klucz", "Anahtarı tut", "الإبقاء على المفتاح",
        }),
        ("RecoveryRemoved", new[]
        {
            "已移除恢复密钥。", "已移除復原金鑰。", "Recovery key removed.",
            "Recovery key removed.", "回復キーを削除しました。",
            "Ключ восстановления удалён.", "Clave de recuperación quitada.",
            "복구 키를 제거했습니다.", "Clé de récupération retirée.",
            "Wiederherstellungsschlüssel entfernt.", "Chiave di ripristino rimossa.",
            "Chave de recuperação removida.", "Đã xóa khóa khôi phục.",
            "ลบคีย์กู้คืนแล้ว", "Kunci pemulihan dihapus.",
            "Usunięto klucz odzyskiwania.", "Kurtarma anahtarı kaldırıldı.",
            "تمت إزالة مفتاح الاسترداد.",
        }),
        ("RecoveryRemoveFail", new[]
        {
            "无法移除：盘可能处于写保护，或已被拔出。",
            "無法移除：碟可能處於寫保護，或已被拔出。",
            "Could not remove the key — the drive may be write-protected or gone.",
            "Could not remove the key — the drive may be write-protected or gone.",
            "削除できませんでした。書き込み禁止か、取り外されている可能性があります。",
            "Не удалось удалить ключ: возможно, флешка защищена от записи или извлечена.",
            "No se pudo quitar la clave: la unidad puede estar protegida contra escritura o desconectada.",
            "키를 제거하지 못했습니다. 드라이브가 쓰기 금지이거나 분리되었을 수 있습니다.",
            "Impossible de retirer la clé : la clé USB est peut-être protégée en écriture ou débranchée.",
            "Schlüssel konnte nicht entfernt werden – der Datenträger ist evtl. schreibgeschützt oder entfernt.",
            "Impossibile rimuovere la chiave: l'unità potrebbe essere protetta da scrittura o rimossa.",
            "Não foi possível remover a chave: a unidade pode estar protegida contra gravação ou removida.",
            "Không thể xóa khóa: ổ có thể đang chống ghi hoặc đã bị rút.",
            "ลบคีย์ไม่สำเร็จ: ไดรฟ์อาจถูกป้องกันการเขียนหรือถูกถอดออก",
            "Tidak dapat menghapus kunci: drive mungkin dilindungi tulis atau sudah dilepas.",
            "Nie można usunąć klucza: nośnik może być zabezpieczony przed zapisem lub odłączony.",
            "Anahtar kaldırılamadı: sürücü yazmaya karşı korumalı veya çıkarılmış olabilir.",
            "تعذّرت إزالة المفتاح: قد يكون القرص محميًا ضد الكتابة أو منزوعًا.",
        }),
        ("RecoveryPick", new[]
        {
            "选择要写入的 U 盘", "選擇要寫入的 USB 磁碟", "Choose a USB drive to write",
            "Choose a USB drive to write", "書き込む USB ドライブを選択",
            "Выберите USB-диск для записи", "Elige la unidad USB que escribir",
            "기록할 USB 드라이브 선택", "Choisissez la clé USB à écrire",
            "USB-Laufwerk zum Beschreiben wählen", "Scegli l'unità USB da scrivere",
            "Escolha a unidade USB a gravar", "Chọn ổ USB để ghi",
            "เลือกไดรฟ์ USB ที่จะเขียน", "Pilih drive USB untuk ditulis",
            "Wybierz dysk USB do zapisu", "Yazılacak USB sürücüyü seçin",
            "اختر محرك USB للكتابة",
        }),
        ("RecoveryCreated", new[]
        {
            "恢复盘已创建：{0}", "復原磁碟已建立：{0}", "Recovery drive created: {0}",
            "Recovery drive created: {0}", "回復ドライブを作成しました：{0}",
            "Диск восстановления создан: {0}", "Unidad de recuperación creada: {0}",
            "복구 드라이브 생성됨: {0}", "Lecteur de récupération créé : {0}",
            "Wiederherstellungslaufwerk erstellt: {0}", "Unitù di ripristino creata: {0}",
            "Unidade de recuperação criada: {0}", "Đã tạo ổ đĩa khôi phục: {0}",
            "สร้างไดรฟ์กู้คืนแล้ว: {0}", "Drive pemulihan dibuat: {0}",
            "Utworzono dysk odzyskiwania: {0}", "Kurtarma sürücüsü oluşturuldu: {0}",
            "تم إنشاء محرك الاسترداد: {0}",
        }),
        ("RecoveryFailed", new[]
        {
            "无法写入该 U 盘。", "無法寫入該 USB 磁碟。", "That drive could not be written.",
            "That drive could not be written.", "このドライブに書き込めませんでした。",
            "Не удалось записать на этот диск.", "No se pudo escribir en esa unidad.",
            "이 드라이브에 쓸 수 없습니다.", "Impossible d'écrire sur ce lecteur.",
            "Auf dieses Laufwerk konnte nicht geschrieben werden.",
            "Impossibile scrivere su questa unità.", "Não foi possível gravar nessa unidade.",
            "Không ghi được vào ổ này.", "เขียนลงไดรฟ์นี้ไม่ได้",
            "Tidak dapat menulis ke drive itu.", "Nie można zapisać na tym dysku.",
            "Bu sürücüye yazılamadı.", "تعذّرت الكتابة على هذا المحرك.",
        }),
        ("RecoveryNoDrive", new[]
        {
            "没有检测到可用的 U 盘。", "沒有偵測到可用的 USB 磁碟。",
            "No USB drive is attached.", "No USB drive is attached.",
            "使用できる USB ドライブがありません。", "USB-диск не подключён.",
            "No hay ninguna unidad USB conectada.", "연결된 USB 드라이브가 없습니다.",
            "Aucune clé USB connectée.", "Kein USB-Laufwerk angeschlossen.",
            "Nessuna unità USB collegata.", "Nenhuma unidade USB conectada.",
            "Không có ổ USB nào.", "ไม่พบไดรฟ์ USB", "Tidak ada drive USB.",
            "Brak dysku USB.", "USB sürücü takılı değil.", "لا يوجد محرك USB موصول.",
        }),
        ("RecoveryPickTitle", new[]
        {
            "请选择恢复盘", "請選擇復原磁碟", "Choose a recovery drive",
            "Choose a recovery drive", "復元ドライブを選択してください",
            "Выберите диск восстановления", "Elija un disco de recuperación",
            "복구 드라이브를 선택하세요", "Choisissez un disque de récupération",
            "Wiederherstellungslaufwerk wählen", "Scegli un'unità di ripristino",
            "Escolha uma unidade de recuperação", "Hãy chọn ổ khôi phục",
            "เลือกไดรฟ์กู้คืน", "Pilih drive pemulihan",
            "Wybierz dysk odzyskiwania", "Bir kurtarma sürücüsü seçin",
            "اختر قرص الاسترداد",
        }),
        ("RecoveryRemovable", new[]
        {
            "可移动磁盘", "可卸除式磁碟", "Removable drive", "Removable drive",
            "リムーバブルドライブ", "Съёмный диск", "Unidad extraíble",
            "이동식 디스크", "Lecteur amovible", "Wechseldatenträger",
            "Unità rimovibile", "Unidade removível", "Ổ di động",
            "ไดรฟ์แบบถอดได้", "Drive lepas pasang", "Dysk wymienny",
            "Çıkarılabilir sürücü", "قرص قابل للإزالة",
        }),
        ("RecoveryUnlockingTitle", new[]
        {
            "正在解锁", "正在解鎖", "Unlocking", "Unlocking",
            "ロックを解除しています", "Разблокировка", "Desbloqueando",
            "잠금 해제 중", "Déverrouillage", "Entsperrung läuft",
            "Sblocco in corso", "Desbloqueando", "Đang mở khóa",
            "กำลังปลดล็อก", "Membuka kunci", "Odblokowywanie",
            "Kilidi açılıyor", "جارٍ فتح القفل",
        }),
        // One line under the picker title: what to do, not what happened.
        ("RecoveryPickHint", new[]
        {
            "插入写有恢复密钥的 U 盘，选择它即可解除停用。",
            "插入寫有復原金鑰的 U 碟，選擇它即可解除停用。",
            "Plug in the drive holding the recovery key, then pick it to lift the lockout.",
            "Plug in the drive holding the recovery key, then pick it to lift the lockout.",
            "回復キーの入ったドライブを挿し、選ぶと停止を解除できます。",
            "Вставьте флешку с ключом восстановления и выберите её, чтобы снять блокировку.",
            "Conecte la unidad que contiene la clave de recuperación y elíjala para quitar el bloqueo.",
            "복구 키가 든 드라이브를 연결하고 선택하면 잠금이 해제됩니다.",
            "Branchez la clé USB contenant la clé de récupération, puis choisissez-la pour lever le blocage.",
            "Stecken Sie den Datenträger mit dem Wiederherstellungsschlüssel an und wählen Sie ihn, um die Sperre aufzuheben.",
            "Collega l'unità con la chiave di ripristino e sceglila per sbloccare.",
            "Conecte a unidade com a chave de recuperação e escolha-a para liberar o bloqueio.",
            "Cắm ổ có khóa khôi phục rồi chọn để gỡ khóa.",
            "เสียบไดรฟ์ที่มีคีย์กู้คืนแล้วเลือกเพื่อปลดล็อก",
            "Pasang drive berisi kunci pemulihan lalu pilih untuk membuka kunci.",
            "Podłącz nośnik z kluczem odzyskiwania i wybierz go, aby zdjąć blokadę.",
            "Kurtarma anahtarı olan sürücüyü takıp seçin; kilit açılır.",
            "أدخل القرص الذي يحمل مفتاح الاسترداد واختره لإلغاء القفل.",
        }),
        ("RecoveryUnlockingBody", new[]
        {
            "很快就好", "很快就好", "Almost there.", "Almost there.",
            "もうすぐ完了します", "Почти готово.", "Casi listo.",
            "곧 완료됩니다.", "Presque terminé.", "Fast fertig.",
            "Quasi fatto.", "Quase pronto.", "Sắp xong rồi.",
            "เกือบเสร็จแล้ว", "Hampir selesai.", "Prawie gotowe.",
            "Neredeyse hazır.", "على وشك الانتهاء.",
        }),
        ("RecoverySuccessTitle", new[]
        {
            "Windows 已准备就绪", "Windows 已準備就緒", "Windows is ready",
            "Windows is ready", "Windows の準備ができました", "Windows готова",
            "Windows está listo", "Windows가 준비되었습니다", "Windows est prêt",
            "Windows ist bereit", "Windows è pronto", "O Windows está pronto",
            "Windows đã sẵn sàng", "Windows พร้อมใช้งานแล้ว",
            "Windows sudah siap", "System Windows jest gotowy",
            "Windows hazır", "Windows جاهز",
        }),
        ("RecoveryFailTitle", new[]
        {
            "出错了 请重新尝试恢复", "發生錯誤 請重新嘗試復原",
            "Something went wrong. Try the recovery again.",
            "Something went wrong. Try the recovery again.",
            "エラーが発生しました。復元をもう一度お試しください。",
            "Произошла ошибка. Повторите восстановление.",
            "Se produjo un error. Intente la recuperación de nuevo.",
            "오류가 발생했습니다. 복구를 다시 시도하세요.",
            "Une erreur s'est produite. Réessayez la récupération.",
            "Ein Fehler ist aufgetreten. Wiederholen Sie die Wiederherstellung.",
            "Si è verificato un errore. Riprovare il ripristino.",
            "Algo deu errado. Tente a recuperação novamente.",
            "Đã xảy ra lỗi. Hãy thử khôi phục lại.",
            "เกิดข้อผิดพลาด โปรดลองกู้คืนอีกครั้ง",
            "Terjadi kesalahan. Coba pemulihan lagi.",
            "Wystąpił błąd. Ponów próbę odzyskiwania.",
            "Bir hata oluştu. Kurtarmayı yeniden deneyin.",
            "حدث خطأ. حاول الاسترداد مرة أخرى.",
        }),
        ("RecoveryBack", new[]
        {
            "返回", "返回", "Back", "Back", "戻る", "Назад", "Volver",
            "뒤로", "Retour", "Zurück", "Indietro", "Voltar", "Quay lại",
            "ย้อนกลับ", "Kembali", "Wróć", "Geri", "رجوع",
        }),
        ("RecoveryRetryPick", new[]
        {
            "重新选择", "重新選擇", "Choose another drive", "Choose another drive",
            "選び直す", "Выбрать другой диск", "Elegir otro disco",
            "다른 드라이브 선택", "Choisir un autre disque", "Anderes Laufwerk wählen",
            "Scegli un'altra unità", "Escolher outra unidade", "Chọn ổ khác",
            "เลือกไดรฟ์อื่น", "Pilih drive lain", "Wybierz inny dysk",
            "Başka sürücü seç", "اختر محركًا آخر",
        }),
        ("RecoveryFailBody", new[]
        {
            "这个盘上没有恢复密钥。U 盘密钥不能当作恢复盘使用，请换一支做过恢复盘的 U 盘。",
            "這個磁碟上沒有復原金鑰。U 碟金鑰不能當作復原磁碟使用，請換一支做過復原磁碟的 U 碟。",
            "That drive has no recovery key on it. A USB unlock key is not a recovery drive — use the stick you made the recovery drive on.",
            "That drive has no recovery key on it. A USB unlock key is not a recovery drive — use the stick you made the recovery drive on.",
            "このドライブに回復キーはありません。USB キーは回復ドライブとして使えません。回復ドライブを作成した USB をお使いください。",
            "На этом диске нет ключа восстановления. USB-ключ не заменяет диск восстановления — используйте тот диск, на который записан ключ восстановления.",
            "Esa unidad no tiene clave de recuperación. La llave USB no sirve como disco de recuperación: use la unidad en la que creó el disco de recuperación.",
            "이 드라이브에는 복구 키가 없습니다. USB 키는 복구 드라이브로 쓸 수 없습니다. 복구 드라이브를 만든 USB를 사용하세요.",
            "Ce disque ne contient aucune clé de récupération. Une clé USB ne fait pas office de disque de récupération : utilisez le disque sur lequel vous l'avez créé.",
            "Auf diesem Laufwerk liegt kein Wiederherstellungsschlüssel. Ein USB-Schlüssel ist kein Wiederherstellungslaufwerk — nehmen Sie den Stick, auf dem Sie es erstellt haben.",
            "Questa unità non contiene una chiave di ripristino. La chiave USB non sostituisce l'unità di ripristino: usi l'unità su cui l'ha creata.",
            "Essa unidade não tem chave de recuperação. A chave USB não substitui a unidade de recuperação: use a unidade em que ela foi criada.",
            "Ổ này không có khóa khôi phục. Khóa USB không dùng thay ổ khôi phục được — hãy dùng ổ mà bạn đã tạo ổ khôi phục.",
            "ไดรฟ์นี้ไม่มีคีย์กู้คืน คีย์ USB ใช้แทนไดรฟ์กู้คืนไม่ได้ โปรดใช้ไดรฟ์ที่คุณสร้างไดรฟ์กู้คืนไว้",
            "Drive ini tidak berisi kunci pemulihan. Kunci USB tidak bisa dipakai sebagai drive pemulihan — gunakan drive tempat Anda membuatnya.",
            "Ten dysk nie zawiera klucza odzyskiwania. Klucz USB nie zastępuje dysku odzyskiwania — użyj dysku, na którym go utworzono.",
            "Bu sürücüde kurtarma anahtarı yok. USB anahtarı kurtarma sürücüsü yerine geçmez — kurtarma sürücüsünü oluşturduğunuz diski kullanın.",
            "لا يوجد مفتاح استرداد على هذا المحرك. مفتاح USB لا يقوم مقام قرص الاسترداد — استخدم القرص الذي أنشأت عليه قرص الاسترداد.",
        }),
        ("RecoveryHasKey", new[]
        {
            "含恢复密钥", "含復原金鑰", "Recovery key found", "Recovery key found",
            "回復キーあり", "Есть ключ восстановления", "Tiene clave de recuperación",
            "복구 키 있음", "Clé de récupération présente", "Schlüssel vorhanden",
            "Chiave presente", "Chave presente", "Có khóa khôi phục",
            "มีคีย์กู้คืน", "Ada kunci pemulihan", "Zawiera klucz",
            "Kurtarma anahtarı var", "يحتوي مفتاح استرداد",
        }),
        ("RecoveryNoKey", new[]
        {
            "无恢复密钥", "無復原金鑰", "No recovery key", "No recovery key",
            "回復キーなし", "Нет ключа восстановления", "Sin clave de recuperación",
            "복구 키 없음", "Aucune clé de récupération", "Kein Schlüssel",
            "Nessuna chiave", "Sem chave", "Không có khóa",
            "ไม่มีคีย์", "Tanpa kunci", "Brak klucza",
            "Anahtar yok", "لا يوجد مفتاح",
        }),
        ("LockRecover", new[]
        {
            "恢复此 PC", "復原此 PC", "Recover this PC", "Recover this PC",
            "この PC を回復", "Восстановить этот ПК", "Recuperar este PC",
            "이 PC 복구", "Récupérer ce PC", "Diesen PC wiederherstellen",
            "Recupera questo PC", "Recuperar este PC", "Khôi phục PC này",
            "กู้คืนพีซีนี้", "Pulihkan PC ini", "Odzyskaj ten komputer",
            "Bu PC'yi kurtar", "استرداد هذا الكمبيوتر",
        }),
        ("LockRecoverBody", new[]
        {
            "请插入恢复盘，插入后会自动恢复。", "請插入復原磁碟，插入後會自動復原。", "Insert the recovery drive. The PC recovers by itself once it is seen.",
            "Insert the recovery drive. The PC recovers by itself once it is seen.", "回復ドライブを挿入してください。検出されると自動で回復します。", "Вставьте диск восстановления — восстановление начнётся автоматически.",
            "Inserta la unidad de recuperación; el equipo se recupera solo al detectarla.", "복구 드라이브를 넣으세요. 인식되면 자동으로 복구됩니다.", "Insérez le lecteur de récupération ; le PC se rétablit dès qu'il est détecté.",
            "Wiederherstellungslaufwerk einlegen — der PC wird automatisch wiederhergestellt.", "Inserisci l'unità di ripristino: il PC si ripristina appena rilevata.", "Insira a unidade de recuperação; o PC se recupera sozinho ao detectá-la.",
            "Hãy cắm ổ đĩa khôi phục, máy sẽ tự khôi phục khi nhận ra.", "ใส่ไดรฟ์กู้คืน แล้วเครื่องจะกู้คืนให้เอง", "Masukkan drive pemulihan; PC pulih sendiri saat terdeteksi.",
            "Włóż dysk odzyskiwania — komputer odzyska się sam.", "Kurtarma sürücüsünü takın; algılandığında PC kendini kurtarır.", "أدخل محرك الاسترداد وسيُسترد الكمبيوتر تلقائيًا.",
        }),
        ("AuthAddTitle", new[]
        {
            "添加认证方式", "新增驗證方式", "Add authentication method",
            "Add authentication method", "認証方法を追加", "Добавить способ",
            "Agregar método", "인증 방법 추가", "Ajouter une méthode",
            "Methode hinzufügen", "Aggiungi metodo", "Adicionar método",
            "Thêm phương thức", "เพิ่มวิธีการ", "Tambah metode", "Dodaj metodę",
            "Yöntem ekle", "إضافة طريقة",
        }),
        ("AuthVerifyTitle", new[]
        {
            "需要验证身份", "需要驗證身分", "Authentication required",
            "Authentication required", "本人確認が必要です", "Требуется аутентификация",
            "Se requiere autenticación", "인증이 필요합니다", "Authentification requise",
            "Authentifizierung erforderlich", "Autenticazione richiesta",
            "Autenticação necessária", "Cần xác thực", "ต้องยืนยันตัวตน",
            "Perlu autentikasi", "Wymagane uwierzytelnienie", "Kimlik doğrulama gerekli",
            "المصادقة مطلوبة",
        }),
        ("AuthUsbInsert", new[]
        {
            "请插入已绑定的 U 盘，然后点「检测」。", "請插入已綁定的 U 碟，然後點「偵測」。",
            "Insert the bound USB key, then choose Check.",
            "Insert the bound USB key, then choose Check.",
            "バインド済みの USB キーを挿入して「確認」を押してください。",
            "Вставьте привязанный USB-ключ и нажмите «Проверить».",
            "Inserte la llave USB vinculada y pulse Comprobar.",
            "바인딩된 USB 키를 넣고 확인을 누르세요.",
            "Insérez la clé USB associée, puis cliquez sur Vérifier.",
            "Stecken Sie den gebundenen USB-Schlüssel ein und wählen Sie Prüfen.",
            "Inserisci la chiave USB associata e scegli Verifica.",
            "Insira a chave USB vinculada e escolha Verificar.",
            "Cắm khóa USB đã liên kết rồi chọn Kiểm tra.",
            "ใส่คีย์ USB ที่ผูกไว้แล้วเลือกตรวจสอบ",
            "Masukkan kunci USB tertaut lalu pilih Periksa.",
            "Włóż powiązany klucz USB i wybierz Sprawdź.",
            "Bağlı USB anahtarını takıp Denetle'yi seçin.",
            "أدخل مفتاح USB المرتبط ثم اختر تحقق.",
        }),
        ("AuthUsbFound", new[]
        {
            "已检测到绑定的 U 盘。", "已偵測到綁定的 U 碟。", "Bound USB key detected.",
            "Bound USB key detected.", "バインド済みの USB キーを検出しました。",
            "Привязанный USB-ключ обнаружен.", "Llave USB vinculada detectada.",
            "바인딩된 USB 키를 찾았습니다.", "Clé USB associée détectée.",
            "Gebundener USB-Schlüssel erkannt.", "Chiave USB associata rilevata.",
            "Chave USB vinculada detectada.", "Đã tìm thấy khóa USB đã liên kết.",
            "พบคีย์ USB ที่ผูกไว้", "Kunci USB tertaut ditemukan.",
            "Wykryto powiązany klucz USB.", "Bağlı USB anahtarı bulundu.",
            "تم العثور على مفتاح USB المرتبط.",
        }),
        ("AuthUsbCheck", new[]
        {
            "检测", "偵測", "Check", "Check", "確認",
            "Проверить", "Comprobar", "확인", "Vérifier",
            "Prüfen", "Verifica", "Verificar", "Kiểm tra",
            "ตรวจสอบ", "Periksa", "Sprawdź", "Denetle",
            "تحقق",
        }),
        ("AuthUsbNone", new[]
        {
            "未检测到已绑定的 U 盘。", "未偵測到已綁定的 U 碟。",
            "No bound USB key detected.", "No bound USB key detected.",
            "バインド済みの USB キーが見つかりません。",
            "Привязанный USB-ключ не найден.",
            "No se detectó la llave USB vinculada.",
            "바인딩된 USB 키를 찾지 못했습니다.",
            "Clé USB associée introuvable.",
            "Gebundener USB-Schlüssel nicht gefunden.",
            "Chiave USB associata non rilevata.",
            "Chave USB vinculada não detectada.",
            "Không thấy khóa USB đã liên kết.",
            "ไม่พบคีย์ USB ที่ผูกไว้",
            "Kunci USB tertaut tidak ditemukan.",
            "Nie wykryto powiązanego klucza USB.",
            "Bağlı USB anahtarı bulunamadı.",
            "لم يتم العثور على مفتاح USB المرتبط.",
        }),
        ("AuthUsbPick", new[]
        {
            "选择用于验证的 U 盘。", "選擇要用於驗證的 U 碟。",
            "Choose the USB drive to verify with.", "Choose the USB drive to verify with.",
            "確認に使う USB ドライブを選びます。",
            "Выберите USB-диск для проверки.",
            "Elija la unidad USB con la que verificar.",
            "확인에 사용할 USB 드라이브를 선택하세요.",
            "Choisissez l'unité USB à vérifier.",
            "Wählen Sie das USB-Laufwerk für die Prüfung.",
            "Scegli l'unità USB da verificare.",
            "Escolha a unidade USB para verificar.",
            "Chọn ổ USB để xác minh.",
            "เลือกไดรฟ์ USB ที่จะใช้ตรวจสอบ",
            "Pilih drive USB untuk verifikasi.",
            "Wybierz dysk USB do weryfikacji.",
            "Doğrulama için USB sürücüsünü seçin.",
            "اختر محرك USB للتحقق.",
        }),
        ("AuthUsbDrive", new[]
        {
            "U 盘", "U 碟", "USB drive", "USB drive", "USB ドライブ", "USB-диск",
            "Unidad USB", "USB 드라이브", "Clé USB", "USB-Laufwerk", "Unità USB",
            "Unidade USB", "Ổ USB", "ไดรฟ์ USB", "Drive USB", "Dysk USB",
            "USB sürücüsü", "محرك USB",
        }),
        ("AuthUsbNoDrive", new[]
        {
            "未检测到 U 盘", "未偵測到 U 碟", "No USB drive found", "No USB drive found",
            "USB ドライブが見つかりません", "USB-диск не найден",
            "No se encontró ninguna unidad USB", "USB 드라이브를 찾지 못했습니다",
            "Aucune clé USB détectée", "Kein USB-Laufwerk gefunden",
            "Nessuna unità USB rilevata", "Nenhuma unidade USB encontrada",
            "Không thấy ổ USB", "ไม่พบไดรฟ์ USB", "Drive USB tidak ditemukan",
            "Nie znaleziono dysku USB", "USB sürücüsü bulunamadı",
            "لم يتم العثور على محرك USB",
        }),
        ("AuthUsbWrong", new[]
        {
            "这个 U 盘不是这台机器绑定的密钥。", "這個 U 碟不是這台機器綁定的金鑰。",
            "This drive is not the key bound to this machine.",
            "This drive is not the key bound to this machine.",
            "この USB はこの PC にバインドされたキーではありません。",
            "Этот диск не является ключом, привязанным к этой машине.",
            "Esta unidad no es la llave vinculada a este equipo.",
            "이 USB는 이 PC에 바인딩된 키가 아닙니다.",
            "Cette clé n'est pas celle associée à cette machine.",
            "Dieses Laufwerk ist nicht der an diesen PC gebundene Schlüssel.",
            "Questa unità non è la chiave associata a questo PC.",
            "Esta unidade não é a chave vinculada a este computador.",
            "Ổ này không phải khóa đã liên kết với máy này.",
            "ไดรฟ์นี้ไม่ใช่คีย์ที่ผูกกับเครื่องนี้",
            "Drive ini bukan kunci yang tertaut ke mesin ini.",
            "Ten dysk nie jest kluczem powiązanym z tym komputerem.",
            "Bu sürücü bu makineye bağlı anahtar değil.",
            "هذا المحرك ليس المفتاح المرتبط بهذا الجهاز.",
        }),
        ("AuthUsbChoose", new[]
        {
            "选择要绑定的 U 盘", "選擇要綁定的 U 碟", "Choose the USB drive to bind",
            "Choose the USB drive to bind", "バインドする USB ドライブを選択",
            "Выберите USB-диск для привязки", "Elija la unidad USB que desea vincular",
            "바인딩할 USB 드라이브 선택", "Choisissez la clé USB à associer",
            "USB-Laufwerk zum Binden wählen", "Scegli l'unità USB da associare",
            "Escolha a unidade USB para vincular", "Chọn ổ USB để liên kết",
            "เลือกไดรฟ์ USB ที่จะผูก", "Pilih drive USB untuk ditautkan",
            "Wybierz dysk USB do powiązania", "Bağlanacak USB sürücüsünü seçin",
            "اختر محرك USB المراد ربطه",
        }),
        ("AuthUsbWrite", new[]
        {
            "密钥会写入所选 U 盘根目录的 .sevenkey 文件。",
            "金鑰會寫入所選 U 碟根目錄的 .sevenkey 檔案。",
            "The key is written to a .sevenkey file in the root of the drive you pick.",
            "The key is written to a .sevenkey file in the root of the drive you pick.",
            "選んだドライブのルートに .sevenkey ファイルとして書き込まれます。",
            "Ключ записывается в файл .sevenkey в корне выбранного диска.",
            "La llave se escribe en un archivo .sevenkey en la raíz de la unidad elegida.",
            "선택한 드라이브 루트에 .sevenkey 파일로 기록됩니다.",
            "La clé est écrite dans un fichier .sevenkey à la racine de la clé choisie.",
            "Der Schlüssel wird als Datei .sevenkey im Stamm des gewählten Laufwerks gespeichert.",
            "La chiave viene scritta in un file .sevenkey nella radice dell'unità scelta.",
            "A chave é gravada em um arquivo .sevenkey na raiz da unidade escolhida.",
            "Khóa được ghi vào tệp .sevenkey ở thư mục gốc của ổ đã chọn.",
            "คีย์จะถูกเขียนลงไฟล์ .sevenkey ที่รากของไดรฟ์ที่เลือก",
            "Kunci ditulis ke berkas .sevenkey di akar drive yang dipilih.",
            "Klucz zostanie zapisany w pliku .sevenkey w katalogu głównym wybranego dysku.",
            "Anahtar, seçilen sürücünün köküne .sevenkey dosyası olarak yazılır.",
            "يُكتب المفتاح في ملف .sevenkey في جذر المحرك الذي تختاره.",
        }),
        ("AuthUsbBind", new[]
        {
            "选择 U 盘并绑定", "選擇 U 碟並綁定", "Choose a drive to bind",
            "Choose a drive to bind", "ドライブを選んでバインド",
            "Выбрать диск для привязки", "Elegir la unidad a vincular",
            "드라이브 선택 후 바인딩", "Choisir la clé à associer",
            "Laufwerk zum Binden wählen", "Scegli l'unità da associare",
            "Escolher a unidade para vincular", "Chọn ổ để liên kết",
            "เลือกไดรฟ์เพื่อผูก", "Pilih drive untuk ditautkan",
            "Wybierz dysk do powiązania", "Bağlanacak sürücüyü seç",
            "اختر محركًا لربطه",
        }),
        ("AuthUsbBound", new[]
        {
            "已绑定密钥", "已綁定金鑰", "Bound key", "Bound key",
            "バインド済みキー", "Привязанный ключ", "Llave vinculada",
            "바인딩된 키", "Clé associée", "Gebundener Schlüssel",
            "Chiave associata", "Chave vinculada", "Khóa đã liên kết",
            "คีย์ที่ผูกไว้", "Kunci tertaut", "Powiązany klucz",
            "Bağlı anahtar", "مفتاح مرتبط",
        }),
        ("AuthNoUsb", new[]
        {
            "未检测到可移动磁盘", "未偵測到可移除磁碟", "No removable drive found",
            "No removable drive found", "リムーバブルドライブが見つかりません",
            "Съёмный диск не найден", "No se encontró ninguna unidad extraíble",
            "이동식 드라이브가 없습니다", "Aucun lecteur amovible détecté",
            "Kein Wechseldatenträger gefunden", "Nessuna unità rimovibile",
            "Nenhuma unidade removível", "Không thấy ổ di động",
            "ไม่พบไดรฟ์แบบถอดได้", "Tidak ada drive lepas",
            "Nie znaleziono dysku wymiennego", "Çıkarılabilir sürücü yok",
            "لا يوجد محرك قابل للإزالة",
        }),
        ("AuthUsbFail", new[]
        {
            "无法写入这个 U 盘", "無法寫入這個 U 碟",
            "Could not write to that drive", "Could not write to that drive",
            "このドライブに書き込めません",
            "Не удалось записать на этот диск",
            "No se pudo escribir en esa unidad",
            "이 드라이브에 쓸 수 없습니다",
            "Impossible d'écrire sur cette clé",
            "Auf dieses Laufwerk kann nicht geschrieben werden",
            "Impossibile scrivere su questa unità",
            "Não foi possível gravar nessa unidade",
            "Không ghi được vào ổ này",
            "เขียนลงไดรฟ์นี้ไม่ได้",
            "Tidak dapat menulis ke drive ini",
            "Nie można zapisać na tym dysku",
            "Bu sürücüye yazılamadı",
            "تعذّرت الكتابة على هذا المحرك",
        }),
        ("AuthHelloUnavailable", new[]
        {
            "此设备不支持 Windows Hello", "此裝置不支援 Windows Hello",
            "Windows Hello is not available on this device",
            "Windows Hello is not available on this device",
            "このデバイスでは Windows Hello を利用できません",
            "Windows Hello недоступен на этом устройстве",
            "Windows Hello no está disponible en este dispositivo",
            "이 장치에서는 Windows Hello를 사용할 수 없습니다",
            "Windows Hello n'est pas disponible sur cet appareil",
            "Windows Hello ist auf diesem Gerät nicht verfügbar",
            "Windows Hello non è disponibile su questo dispositivo",
            "O Windows Hello não está disponível neste dispositivo",
            "Thiết bị này không hỗ trợ Windows Hello",
            "อุปกรณ์นี้ไม่รองรับ Windows Hello",
            "Windows Hello tidak tersedia di perangkat ini",
            "Windows Hello jest niedostępny na tym urządzeniu",
            "Windows Hello bu cihazda kullanılamıyor",
            "Windows Hello غير متاح على هذا الجهاز",
        }),
        ("AuthLocked", new[]
        {
            "尝试次数过多，请稍后再试。", "嘗試次數過多，請稍後再試。",
            "Too many attempts. Try again later.", "Too many attempts. Try again later.",
            "試行回数が多すぎます。後でもう一度お試しください。",
            "Слишком много попыток. Повторите позже.",
            "Demasiados intentos. Inténtelo más tarde.",
            "시도 횟수가 너무 많습니다. 나중에 다시 시도하세요.",
            "Trop de tentatives. Réessayez plus tard.",
            "Zu viele Versuche. Später erneut versuchen.",
            "Troppi tentativi. Riprova più tardi.",
            "Muitas tentativas. Tente mais tarde.",
            "Quá nhiều lần thử. Hãy thử lại sau.",
            "พยายามหลายครั้งเกินไป โปรดลองใหม่ภายหลัง",
            "Terlalu banyak percobaan. Coba lagi nanti.",
            "Zbyt wiele prób. Spróbuj później.",
            "Çok fazla deneme. Sonra tekrar deneyin.",
            "محاولات كثيرة جدًا. حاول لاحقًا.",
        }),
        ("AuthNeedOne", new[]
        {
            "至少选择一种认证方式", "至少選擇一種驗證方式", "Choose at least one method",
            "Choose at least one method", "認証方法を 1 つ以上選んでください",
            "Выберите хотя бы один способ", "Elija al menos un método",
            "방법을 하나 이상 선택하세요", "Choisissez au moins une méthode",
            "Mindestens eine Methode wählen", "Scegli almeno un metodo",
            "Escolha pelo menos um método", "Chọn ít nhất một phương thức",
            "เลือกอย่างน้อยหนึ่งวิธี", "Pilih minimal satu metode",
            "Wybierz co najmniej jedną metodę", "En az bir yöntem seçin",
            "اختر طريقة واحدة على الأقل",
        }),
        ("AuthOneOnly", new[]
        {
            "管理员只能使用一种认证方式", "管理員只能使用一種驗證方式",
            "An administrator can use only one method",
            "An administrator can use only one method",
            "管理者が使える認証方法は 1 つだけです",
            "Администратор может использовать только один способ",
            "Un administrador solo puede usar un método",
            "관리자는 한 가지 방법만 사용할 수 있습니다",
            "Un administrateur ne peut utiliser qu'une méthode",
            "Ein Administrator kann nur eine Methode verwenden",
            "Un amministratore può usare un solo metodo",
            "Um administrador pode usar apenas um método",
            "Quản trị viên chỉ dùng được một phương thức",
            "ผู้ดูแลระบบใช้ได้เพียงวิธีเดียว",
            "Administrator hanya dapat memakai satu metode",
            "Administrator może używać tylko jednej metody",
            "Yönetici yalnızca bir yöntem kullanabilir",
            "يمكن للمدير استخدام طريقة واحدة فقط",
        }),
        ("AuthClearConfirm", new[]
        {
            "确定要清除此授权等级的认证方式吗？", "確定要清除此授權等級的驗證方式嗎？",
            "Clear the methods for this level?", "Clear the methods for this level?",
            "このレベルの認証方法をクリアしますか？",
            "Очистить способы для этого уровня?",
            "¿Borrar los métodos de este nivel?",
            "이 수준의 인증 방법을 지울까요?",
            "Effacer les méthodes de ce niveau ?",
            "Methoden dieser Stufe löschen?",
            "Cancellare i metodi di questo livello?",
            "Limpar os métodos deste nível?",
            "Xóa phương thức của cấp này?",
            "ล้างวิธีการของระดับนี้หรือไม่",
            "Hapus metode untuk tingkat ini?",
            "Wyczyścić metody tego poziomu?",
            "Bu düzeyin yöntemleri temizlensin mi?",
            "مسح طرق هذا المستوى؟",
        }),
        ("AuthWrong", new[]
        {
            "验证失败", "驗證失敗", "Verification failed", "Verification failed",
            "認証に失敗しました", "Проверка не пройдена", "Verificación fallida", "인증 실패",
            "Échec de la vérification", "Überprüfung fehlgeschlagen",
            "Verifica non riuscita", "Falha na verificação", "Xác thực thất bại",
            "การยืนยันล้มเหลว", "Verifikasi gagal", "Weryfikacja nieudana",
            "Doğrulama başarısız", "فشل التحقق",
        }),
        ("Act_Open", new[]
        {
            "打开主界面", "開啟主畫面", "Open the console", "Open the console",
            "メイン画面を開く", "Открыть консоль", "Abrir la consola", "기본 화면 열기",
            "Ouvrir la console", "Konsole öffnen", "Apri la console", "Abrir o console",
            "Mở giao diện chính", "เปิดหน้าหลัก", "Buka konsol", "Otwórz konsolę",
            "Konsolu aç", "فتح الواجهة الرئيسية",
        }),
        ("Act_Exit", new[]
        {
            "退出应用", "結束應用程式", "Exit application", "Exit application",
            "アプリを終了", "Выход из приложения", "Salir de la aplicación", "앱 종료",
            "Quitter l'application", "App beenden", "Esci dall'app", "Sair do aplicativo",
            "Thoát ứng dụng", "ออกจากแอป", "Keluar dari aplikasi", "Zakończ aplikację",
            "Uygulamadan çık", "الخروج من التطبيق",
        }),
        ("Act_Settings", new[]
        {
            "修改设置", "修改設定", "Change settings", "Change settings", "設定の変更",
            "Изменение настроек", "Cambiar la configuración", "설정 변경",
            "Modifier les paramètres", "Einstellungen ändern", "Modifica impostazioni",
            "Alterar configurações", "Thay đổi cài đặt", "เปลี่ยนการตั้งค่า",
            "Ubah pengaturan", "Zmień ustawienia", "Ayarları değiştir",
            "تغيير الإعدادات",
        }),
        ("Act_Auth", new[]
        {
            "管理认证方式", "管理驗證方式", "Manage authentication", "Manage authentication",
            "認証の管理", "Управление аутентификацией", "Gestionar autenticación",
            "인증 관리", "Gérer l'authentification", "Authentifizierung verwalten",
            "Gestisci autenticazione", "Gerenciar autenticação", "Quản lý xác thực",
            "จัดการการยืนยันตัวตน", "Kelola autentikasi", "Zarządzaj uwierzytelnianiem",
            "Kimlik doğrulamayı yönet", "إدارة المصادقة",
        }),
        ("Act_Limits", new[]
        {
            "修改限制策略", "修改限制策略", "Change lockout policy", "Change lockout policy",
            "制限ポリシーの変更", "Изменение политики блокировки",
            "Cambiar la directiva de bloqueo", "제한 정책 변경",
            "Modifier la stratégie de verrouillage", "Sperrrichtlinie ändern",
            "Modifica il criterio di blocco", "Alterar a política de bloqueio",
            "Thay đổi chính sách giới hạn", "เปลี่ยนนโยบายการจำกัด",
            "Ubah kebijakan pembatasan", "Zmień zasady blokady",
            "Kısıtlama ilkesini değiştir", "تغيير سياسة القيود",
        }),
        ("Act_Quiet", new[]
        {
            "修改停用时段", "修改停用時段", "Change quiet hours", "Change quiet hours",
            "停止時間帯の変更", "Изменение времени отключения",
            "Cambiar el horario de desactivación", "중지 시간대 변경",
            "Modifier les heures de désactivation", "Ruhezeiten ändern",
            "Modifica gli orari di disattivazione", "Alterar o horário de desativação",
            "Thay đổi khung giờ vô hiệu hóa", "เปลี่ยนช่วงเวลาปิดใช้งาน",
            "Ubah jam nonaktif", "Zmień godziny wyłączenia",
            "Devre dışı saatlerini değiştir", "تغيير ساعات التعطيل",
        }),
        ("Act_Policy", new[]
        {
            "修改授权设置", "修改授權設定", "Change authorization", "Change authorization",
            "承認設定の変更", "Изменение авторизации", "Cambiar la autorización",
            "권한 설정 변경", "Modifier l'autorisation", "Autorisierung ändern",
            "Modifica l'autorizzazione", "Alterar a autorização", "Thay đổi phân quyền",
            "เปลี่ยนการอนุญาต", "Ubah otorisasi", "Zmień autoryzację",
            "Yetkilendirmeyi değiştir", "تغيير التفويض",
        }),
        ("Act_Reset", new[]
        {
            "恢复默认设置", "還原預設設定", "Restore defaults", "Restore defaults",
            "既定値に戻す", "Сбросить настройки", "Restaurar valores", "기본값 복원",
            "Rétablir les valeurs par défaut", "Standard wiederherstellen",
            "Ripristina valori", "Restaurar padrões", "Khôi phục mặc định",
            "คืนค่าเริ่มต้น", "Pulihkan default", "Przywróć domyślne",
            "Varsayılanlara dön", "استعادة الإعدادات الافتراضية",
        }),
        // The oldest format was two plain words in a visible file. It is
        // refused now, but "no key here" would be a lie: there is one, it is
        // just from a version that could not be told apart from a forgery.
        ("RecoveryLegacyKey", new[]
        {
            "旧版钥匙 · 已停用",
            "舊版金鑰 · 已停用",
            "Old key · retired",
            "Old key · retired",
            "旧形式キー・廃止",
            "Старый ключ · отключён",
            "Clave antigua · retirada",
            "구형 키 · 사용 중지",
            "Ancienne clé · retirée",
            "Alter Schlüssel · außer Betrieb",
            "Chiave vecchia · ritirata",
            "Chave antiga · retirada",
            "Khóa cũ · đã bỏ",
            "คีย์รุ่นเก่า · เลิกใช้",
            "Kunci lama · dimatikan",
            "Stary klucz · wycofany",
            "Eski anahtar · kullanım dışı",
            "مفتاح قديم · ملغى",
        }),
        ("RecoveryFailLegacy", new[]
        {
            "这枚盘上是一枚更早版本写下的恢复密钥。那种格式只有两行明文，谁都能照着抄一份，所以已经不认它了。请在这台电脑上重新制作一枚。",
            "這枚碟上是一枚更早版本寫下的復原金鑰。那種格式只有兩行明文，誰都能照著抄一份，所以已經不認它了。請在這台電腦上重新製作一枚。",
            "This drive carries a recovery key written by an earlier version. That format was two lines of plain text, so anyone could copy it, and it is no longer accepted. Make a fresh key on this PC.",
            "This drive carries a recovery key written by an earlier version. That format was two lines of plain text, so anyone could copy it, and it is no longer accepted. Make a fresh key on this PC.",
            "このドライブの回復キーは旧形式です。あの形式は二行の平文で、誰でも書き写せたため、もう受け付けません。この PC で作り直してください。",
            "На этой флешке ключ старого формата. Тот формат — две строки открытого текста, его мог переписать кто угодно, поэтому он больше не принимается. Сделайте новый ключ на этом ПК.",
            "Esta unidad trae una clave de una versión anterior. Ese formato eran dos líneas de texto plano que cualquiera podía copiar, así que ya no se acepta. Cree una clave nueva en este PC.",
            "이 드라이브에는 이전 버전이 만든 복구 키가 있습니다. 그 형식은 평문 두 줄이라 누구나 베낄 수 있었기에 더는 받지 않습니다. 이 PC에서 새로 만드세요.",
            "Cette clé USB contient une clé d'une version antérieure. Ce format tenait en deux lignes de texte en clair, que n'importe qui pouvait recopier ; il n'est plus accepté. Créez une nouvelle clé sur ce PC.",
            "Dieser Datenträger enthält einen Schlüssel einer älteren Version. Dieses Format waren zwei Zeilen Klartext, die jeder abschreiben konnte, also wird er nicht mehr akzeptiert. Erstellen Sie einen neuen Schlüssel auf diesem PC.",
            "Questa unità contiene una chiave di una versione precedente. Quel formato erano due righe di testo in chiaro, che chiunque poteva copiare, quindi non è più accettato. Creane una nuova su questo PC.",
            "Esta unidade tem uma chave de uma versão anterior. Aquele formato eram duas linhas de texto simples que qualquer um podia copiar, por isso não é mais aceite. Crie uma chave nova neste PC.",
            "Ổ này chứa khóa do phiên bản cũ tạo. Định dạng đó chỉ là hai dòng chữ thường, ai cũng chép được, nên không còn được chấp nhận. Hãy tạo khóa mới trên máy này.",
            "ไดรฟ์นี้มีคีย์จากเวอร์ชันเก่า รูปแบบนั้นเป็นข้อความธรรมดาสองบรรทัดที่ใครก็ลอกได้ จึงไม่รับแล้ว สร้างคีย์ใหม่บนเครื่องนี้",
            "Drive ini berisi kunci dari versi lama. Format itu hanya dua baris teks biasa yang bisa disalin siapa saja, jadi tidak diterima lagi. Buat kunci baru di PC ini.",
            "Ten nośnik zawiera klucz ze starszej wersji. Ten format to dwie linie zwykłego tekstu, które każdy mógł przepisać, więc nie jest już przyjmowany. Utwórz nowy klucz na tym PC.",
            "Bu sürücüde eski sürümün yazdığı bir anahtar var. O biçim herkesin kopyalayabileceği iki satır düz metindi, artık kabul edilmiyor. Bu PC'de yeni bir anahtar oluşturun.",
            "هذا القرص يحمل مفتاحًا كتبه إصدار أقدم. كان ذلك التنسيق سطرين من نص عادي يستطيع أي أحد نسخه، لذا لم يعد مقبولًا. أنشئ مفتاحًا جديدًا على هذا الجهاز.",
        }),
        // The same verdict, said inside the reset dialog instead of the lock
        // screen: shorter, because the picker right above already named the
        // drive.
        ("ResetLegacyKey", new[]
        {
            "这枚盘上是一枚旧版恢复密钥，已经不能用了。请在这台电脑上重新制作一枚。",
            "這枚碟上是一枚舊版復原金鑰，已經不能用了。請在這台電腦上重新製作一枚。",
            "This drive has an old-format recovery key, which is no longer accepted. Make a new key on this PC.",
            "This drive has an old-format recovery key, which is no longer accepted. Make a new key on this PC.",
            "このドライブの回復キーは旧形式で、もう使えません。この PC で作り直してください。",
            "На этой флешке ключ старого формата, он больше не принимается. Сделайте новый на этом ПК.",
            "Esta unidad tiene una clave de formato antiguo, que ya no se acepta. Cree una nueva en este PC.",
            "이 드라이브에는 구형 복구 키가 있어 더는 쓸 수 없습니다. 이 PC에서 새로 만드세요.",
            "Cette clé USB a une clé à l'ancien format, qui n'est plus acceptée. Créez-en une nouvelle sur ce PC.",
            "Dieser Datenträger hat einen Schlüssel im alten Format, das nicht mehr akzeptiert wird. Erstellen Sie einen neuen auf diesem PC.",
            "Questa unità ha una chiave in formato vecchio, non più accettata. Creane una nuova su questo PC.",
            "Esta unidade tem uma chave em formato antigo, que já não é aceite. Crie uma nova neste PC.",
            "Ổ này có khóa định dạng cũ, không còn dùng được. Hãy tạo khóa mới trên máy này.",
            "ไดรฟ์นี้มีคีย์รูปแบบเก่าที่ใช้ไม่ได้แล้ว สร้างคีย์ใหม่บนเครื่องนี้",
            "Drive ini berisi kunci format lama yang tidak dipakai lagi. Buat kunci baru di PC ini.",
            "Ten nośnik ma klucz w starym formacie, już nieprzyjmowany. Utwórz nowy na tym PC.",
            "Bu sürücüde artık kabul edilmeyen eski biçimde bir anahtar var. Bu PC'de yenisini oluşturun.",
            "هذا القرص يحمل مفتاحًا بالتنسيق القديم لم يعد مقبولًا. أنشئ مفتاحًا جديدًا على هذا الجهاز.",
        }),
    };

    private static readonly Dictionary<string, Dictionary<string, string>> Tables = Build();

    /// <summary>Rows that did not carry one value per language. Empty in a
    /// healthy build; the i18n check script asserts on it.</summary>
    public static IReadOnlyList<string> Problems { get; } = CollectProblems();

    public static string T(string key)
    {
        if (Tables.TryGetValue(Localization.Current, out var table) && table.TryGetValue(key, out var value))
        {
            return value;
        }
        if (Tables.TryGetValue(Localization.FallbackId, out var fallback) && fallback.TryGetValue(key, out var fb))
        {
            return fb;
        }
        if (Tables.TryGetValue("en-US", out var en) && en.TryGetValue(key, out var enValue))
        {
            return enValue;
        }
        return key;
    }

    /// <summary>Keys the pack covers, for the coverage check.</summary>
    public static IReadOnlyList<string> Keys => Rows.Select(r => r.Key).ToArray();

    private static Dictionary<string, Dictionary<string, string>> Build()
    {
        var tables = new Dictionary<string, Dictionary<string, string>>();
        foreach (var language in Languages)
        {
            tables[language] = new Dictionary<string, string>();
        }

        foreach (var (key, values) in Rows)
        {
            for (int i = 0; i < Languages.Length && i < values.Length; i++)
            {
                tables[Languages[i]][key] = values[i];
            }
        }
        return tables;
    }

    private static List<string> CollectProblems()
    {
        var problems = new List<string>();
        foreach (var (key, values) in Rows)
        {
            if (values.Length != Languages.Length)
            {
                problems.Add($"{key}: {values.Length}/{Languages.Length}");
            }
        }
        return problems;
    }
}
