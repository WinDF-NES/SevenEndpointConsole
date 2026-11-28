import io

p = 'Services/Localization.cs'
s = io.open(p, encoding='utf-8').read()

zh_anchor = '            ["Web_NeedAdmin"] = "写入 hosts 需要管理员权限。",\n'
zh_add = '''            ["Web_NeedAdmin"] = "写入 hosts 需要管理员权限。",
            ["Web_NeedAdminHint"] = "拦截要改系统 hosts 文件，必须由管理员执行。重启一次之后，开关和更新都不再提示。",
            ["Web_RestartAdmin"] = "以管理员身份重启",
            ["Web_AdminRunning"] = "已以管理员身份运行",

            ["Web_Cats"] = "拦截分类",
            ["Web_CatsDesc"] = "按来源分组的规则库。开启一个分类，它下面的域名就会写进 hosts；分类里的「更新」会从公开源拉取完整列表。",
            ["Web_CatAds"] = "广告与追踪",
            ["Web_CatAdsDesc"] = "广告联盟、统计与行为追踪域名。挡掉它们通常还能让网页快一点。",
            ["Web_CatGambling"] = "赌博与博彩",
            ["Web_CatGamblingDesc"] = "在线赌场、体育博彩、彩票与扑克站点。",
            ["Web_CatAdult"] = "色情与成人内容",
            ["Web_CatAdultDesc"] = "成人视频、直播与图片站点。",
            ["Web_CatScam"] = "诈骗与钓鱼",
            ["Web_CatScamDesc"] = "仿冒银行、支付、快递与账号验证的钓鱼域名，以及恶意软件分发站。",
            ["Web_CatSilverfox"] = "银狐木马",
            ["Web_CatSilverfoxDesc"] = "银狐（Silver Fox）团伙常用的仿冒下载与远控诱饵域名，更新最勤。",
            ["Web_BuiltinCount"] = "内置 {0} 条",
            ["Web_LiveCount"] = "{0} 条",
            ["Web_UpdatedAt"] = "已更新 {0}",
            ["Web_NotUpdated"] = "未更新过，使用内置样本",
            ["Web_Update"] = "更新",
            ["Web_Updating"] = "更新中…",
            ["Web_UpdateDone"] = "已更新：{0} 条",
            ["Web_UpdateFail"] = "更新失败：{0}",
            ["Web_Total"] = "生效 {0} 条",
            ["Web_NoRules"] = "没有启用任何分类，也没有自定义域名，hosts 里不会写入任何东西。",
            ["Web_Custom"] = "自定义黑名单",
            ["Web_AllowTitle"] = "白名单",
            ["Web_AllowHint"] = "白名单里的域名永远放行，即使它同时命中某个分类。",
'''

tw_anchor = '            ["Web_NeedAdmin"] = "寫入 hosts 需要系統管理員權限。",\n'
tw_add = '''            ["Web_NeedAdmin"] = "寫入 hosts 需要系統管理員權限。",
            ["Web_NeedAdminHint"] = "攔截要改系統 hosts 檔案，必須由系統管理員執行。重新啟動一次之後，開關與更新都不再提示。",
            ["Web_RestartAdmin"] = "以系統管理員身分重新啟動",
            ["Web_AdminRunning"] = "已以系統管理員身分執行",

            ["Web_Cats"] = "攔截分類",
            ["Web_CatsDesc"] = "依來源分組的規則庫。開啟一個分類，其下的網域就會寫入 hosts；分類裡的「更新」會從公開來源拉取完整清單。",
            ["Web_CatAds"] = "廣告與追蹤",
            ["Web_CatAdsDesc"] = "廣告聯播網、統計與行為追蹤網域。擋掉它們通常還能讓網頁快一點。",
            ["Web_CatGambling"] = "賭博與博彩",
            ["Web_CatGamblingDesc"] = "線上賭場、運動博彩、彩票與撲克網站。",
            ["Web_CatAdult"] = "色情與成人內容",
            ["Web_CatAdultDesc"] = "成人影片、直播與圖片網站。",
            ["Web_CatScam"] = "詐騙與釣魚",
            ["Web_CatScamDesc"] = "仿冒銀行、支付、快遞與帳號驗證的釣魚網域，以及惡意程式散布站。",
            ["Web_CatSilverfox"] = "銀狐木馬",
            ["Web_CatSilverfoxDesc"] = "銀狐（Silver Fox）集團常用的仿冒下載與遠端控制誘餌網域，更新最頻繁。",
            ["Web_BuiltinCount"] = "內建 {0} 筆",
            ["Web_LiveCount"] = "{0} 筆",
            ["Web_UpdatedAt"] = "已更新 {0}",
            ["Web_NotUpdated"] = "未更新過，使用內建樣本",
            ["Web_Update"] = "更新",
            ["Web_Updating"] = "更新中…",
            ["Web_UpdateDone"] = "已更新：{0} 筆",
            ["Web_UpdateFail"] = "更新失敗：{0}",
            ["Web_Total"] = "生效 {0} 筆",
            ["Web_NoRules"] = "沒有啟用任何分類，也沒有自訂網域，hosts 不會寫入任何內容。",
            ["Web_Custom"] = "自訂黑名單",
            ["Web_AllowTitle"] = "白名單",
            ["Web_AllowHint"] = "白名單中的網域永遠放行，即使同時命中某個分類。",
'''

en_anchor = '            ["Web_NeedAdmin"] = "Writing the hosts file needs administrator rights.",\n'
en_add = '''            ["Web_NeedAdmin"] = "Writing the hosts file needs administrator rights.",
            ["Web_NeedAdminHint"] = "Blocking rewrites the system hosts file, which only an administrator can do. Restart once and neither the switch nor an update asks again.",
            ["Web_RestartAdmin"] = "Restart as administrator",
            ["Web_AdminRunning"] = "Running as administrator",

            ["Web_Cats"] = "Block lists",
            ["Web_CatsDesc"] = "Rule sets grouped by source. Turning one on writes its domains into hosts; Update inside a row pulls the full list from the public feed.",
            ["Web_CatAds"] = "Ads and trackers",
            ["Web_CatAdsDesc"] = "Ad networks, analytics and behavioural tracking. Blocking them usually makes pages load faster too.",
            ["Web_CatGambling"] = "Gambling and betting",
            ["Web_CatGamblingDesc"] = "Online casinos, sportsbooks, lotteries and poker rooms.",
            ["Web_CatAdult"] = "Adult content",
            ["Web_CatAdultDesc"] = "Adult video, cam and image sites.",
            ["Web_CatScam"] = "Scams and phishing",
            ["Web_CatScamDesc"] = "Look-alike banking, payment, parcel and account-verification domains, plus malware drop sites.",
            ["Web_CatSilverfox"] = "Silver Fox trojan",
            ["Web_CatSilverfoxDesc"] = "Fake-download and remote-access lures used by the Silver Fox group. Refreshes most often.",
            ["Web_BuiltinCount"] = "{0} bundled",
            ["Web_LiveCount"] = "{0} entries",
            ["Web_UpdatedAt"] = "updated {0}",
            ["Web_NotUpdated"] = "never updated - using the bundled sample",
            ["Web_Update"] = "Update",
            ["Web_Updating"] = "Updating...",
            ["Web_UpdateDone"] = "Updated: {0} entries",
            ["Web_UpdateFail"] = "Update failed: {0}",
            ["Web_Total"] = "{0} in effect",
            ["Web_NoRules"] = "No category is on and no domain was added by hand, so nothing is written to hosts.",
            ["Web_Custom"] = "Custom blocklist",
            ["Web_AllowTitle"] = "Allowlist",
            ["Web_AllowHint"] = "Domains here always pass, even when a category also lists them.",
'''

for anchor, add in ((zh_anchor, zh_add), (tw_anchor, tw_add), (en_anchor, en_add)):
    if anchor not in s:
        raise SystemExit('anchor missing: ' + anchor[:50])
    s = s.replace(anchor, add, 1)

io.open(p, 'w', encoding='utf-8', newline='').write(s)
print('localization patched')
