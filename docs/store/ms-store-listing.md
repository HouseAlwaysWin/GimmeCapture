# Microsoft Store 上架資訊包（GimmeCapture）

為 Partner Center 提交準備的全部材料：逐欄位文案（en-US / zh-TW / ja-JP）、資產清單、
分級問卷建議、技術資料與提交步驟。隨版本更新「What's New」即可重複使用。

---

## 0. 帳戶與前置（一次性）

1. 到 <https://storedeveloper.microsoft.com> 註冊**個人開發者帳戶**：從這裡進入免費，需要政府核發的證件和自拍驗證
   （從舊入口進入仍可能收一次性 US$19）。目前的發行者顯示名稱是 `MartinWang`。
2. 在 Partner Center「Apps and games」→ **Reserve a product name**：`GimmeCapture`。
   保留後到「Product identity」，把 `Package/Identity/Name`、`Package/Identity/Publisher`、
   `Package/Properties/PublisherDisplayName` 三個值填進 `packaging/msix/store-identity.json`（不是機密；已於 2026-12-28 填好）。
3. 隱私政策 URL（商店必填，app 有網路功能）：
   `https://github.com/HouseAlwaysWin/GimmeCapture/blob/main/PRIVACY.md`

## 1. 提交路線：MSIX

GitHub 版和 Store 版是**同一份編譯結果**，Store 版只是包成 MSIX，由微軟代簽，安裝時沒有 SmartScreen 警告。
程式啟動時判斷自己是不是從套件安裝的（`StorePackage.IsCurrent`），差異只有：

| | GitHub 版 | Store 版 |
|---|---|---|
| 更新 | 內建更新 | Store 更新，內建更新不顯示也不連線 |
| 開機啟動 | Run 登錄值 | 套件的 StartupTask |
| 以系統管理員身分執行 | 有 | 不提供（需要另外審核的權限） |
| 設定、模型、暫存檔 | `%LOCALAPPDATA%\GimmeCapture` | 套件自己的資料夾，更新後保留，解除安裝時一併移除 |

直接提交現有安裝檔（EXE 網址）**行不通**：Store 政策 10.2.9 要求安裝檔和裡面每個 PE 檔都要有受信任憑證的簽章，
微軟不代簽，而我們沒有簽章。

## 2. 商店屬性

- **Category**: Utilities & tools（替代：Productivity）
- **Pricing**: Free；Markets：全部
- **System requirements**: Windows 10 version 2004 (build 19041) 以上、x64；
  建議 8 GB RAM（AI 模組另需磁碟空間，依模組 5 MB–2.5 GB）
- Copyright: `© 2026 HouseAlwaysWin — GPL-3.0`（源碼：repo 連結）
- Website / Support contact: repo 首頁 / repo Issues
- 是否存取個人資訊：**Yes**（螢幕、麥克風、網路攝影機，只在本機），並填隱私政策 URL
- Product declarations：勾「generative AI features」（翻譯由語言模型產生；政策 11.16 要求在文案揭露並提供回報方式）；
  取消「automatic backups to OneDrive」（資料夾裡有擷取歷史）與「record and broadcast clips」（只適用於遊戲）

## 3. Listing 文案 — en-US

- **Short description**（100 字內）:
  > The one tool to snip, record, translate, and pin your screen — with local AI, no account, no telemetry.
- **Description**:
  > GimmeCapture is a fast, privacy-first screen capture studio. Snip any region (menus and
  > dropdowns stay open), record your screen with system + mic audio, webcam picture-in-picture
  > and a keystroke overlay, stitch scrolling pages into one tall image, translate on-screen text
  > with local OCR, keep captures on top as floating pins, and re-encode videos with the built-in
  > compressor (H.264/H.265/AV1/GIF/WebM) — all in one app.
  >
  > Everything runs on your machine: OCR, translation, background removal and smart selection are
  > local AI modules you download on demand. No account, no telemetry, no uploads.
  >
  > Translations are written by a generative AI model running on your PC and can be wrong or inappropriate. Report
  > such results at https://github.com/HouseAlwaysWin/GimmeCapture/issues
- **App features**（每條 ≤200 字）:
  1. Region snip that keeps right-click menus, dropdowns and the Start menu open
  2. Screen recording with system/mic audio, webcam PiP, keystroke overlay; MP4/MKV/GIF/WebM/MOV
  3. Auto-stop recording at a set length or file size — then pin or save automatically
  4. Scrolling capture: stitch long pages or chats into one tall image
  5. Quick OCR (Shift+F4) copies text out of any region, with auto language detection
  6. On-screen translation overlays powered by fully local AI
  7. Floating pin windows for images and video clips, always on top
  8. Video compressor with batch queue, two-pass target size and trim/speed/crop editor
  9. Annotations: arrows, boxes, text, mosaic/blur redaction, highlighter, step markers
  10. Local AI only — background removal, smart selection, OCR; nothing is uploaded
  11. Custom hotkeys, file-name templates, capture history, three UI languages
- **Search terms**（≤7 組，各 ≤30 字）: `screenshot` / `screen recorder` / `snipping tool` /
  `OCR` / `screen translate` / `GIF recorder` / `video compressor`
- **What's New 範本**: 摘錄 CHANGELOG 當版重點 3–5 條。

## 4. Listing 文案 — zh-TW

- **簡短描述**:
  > 截圖、錄影、翻譯、釘選一把罩——本地 AI、免帳號、零遙測的螢幕擷取工具。
- **描述**:
  > GimmeCapture 是一套快速、隱私優先的螢幕擷取工作室。框選任意區域（右鍵選單與下拉選單
  > 不會消失）、錄製螢幕（系統＋麥克風音訊、網路攝影機子母畫面、按鍵顯示）、把長網頁捲動
  > 拼接成一張長圖、用本地 OCR 翻譯畫面文字、把擷取內容釘選在最上層，還內建影片壓縮器
  > （H.264/H.265/AV1/GIF/WebM）——全部在一個 app 裡。
  >
  > 一切都在你的電腦上運作：OCR、翻譯、去背、智慧選取都是依需求下載的本地 AI 模組。
  > 無帳號、無遙測、不上傳。
  >
  > 翻譯由在你電腦上執行的生成式 AI 模型產生，內容可能有誤或不當，請到
  > https://github.com/HouseAlwaysWin/GimmeCapture/issues 回報。
- **功能條列**: 對照 en-US 第 1–11 條翻譯（1 框選時選單不消失…11 自訂快捷鍵、檔名模板、
  擷取歷史、三種介面語言）。
- **搜尋關鍵字**: `截圖` / `螢幕錄影` / `螢幕翻譯` / `OCR` / `GIF 錄製` / `影片壓縮` / `釘選`

## 5. Listing 文案 — ja-JP

- **簡短描述**:
  > スクショ・録画・翻訳・ピン留めをこれ一本で。ローカル AI、アカウント不要、テレメトリなし。
- **描述**:
  > GimmeCapture は高速でプライバシー第一のスクリーンキャプチャスタジオ。右クリックメニューや
  > ドロップダウンを閉じずに範囲キャプチャ、システム音＋マイク・Web カメラ PiP・キー入力表示
  > 付きの画面録画、長いページを 1 枚につなぐスクロールキャプチャ、ローカル OCR による画面翻訳、
  > 最前面に固定するピンウィンドウ、そして内蔵の動画圧縮（H.264/H.265/AV1/GIF/WebM）まで、
  > すべてを 1 つのアプリで。
  >
  > 処理はすべてローカル：OCR・翻訳・背景除去・スマート選択は必要時にダウンロードする
  > ローカル AI モジュールです。アカウント不要、テレメトリなし、アップロードなし。
  >
  > 翻訳はお使いの PC 上で動作する生成 AI モデルが作成するため、誤りや不適切な内容を含むことがあります。
  > 見つけた場合は https://github.com/HouseAlwaysWin/GimmeCapture/issues へご報告ください。
- **機能条列**: en-US 1–11 を翻訳。
- **検索キーワード**: `スクリーンショット` / `画面録画` / `画面翻訳` / `OCR` / `GIF` /
  `動画圧縮` / `ピン留め`

## 6. 資產清單（需在 Windows 上產出）

- **1:1 App tile icon** 300×300 PNG：`docs/store/assets/app-tile-300.png`（`scripts/draw-app-icon.py` 產生）。
- **螢幕截圖**：至少 1 張、建議 4 張以上，PNG，1366×768 以上。建議畫面（三語各一套最佳，至少英文）：
  1. Snip 框選中（工具列展開、放大鏡可見）
  2. 錄影中（工具列 + 音量表 + 按鍵顯示 + 網攝 PiP）
  3. 翻譯覆蓋（原文→譯文疊層）
  4. 釘選視窗（圖＋影片各一浮在桌面）
  5. 壓縮編輯器（時間軸、裁切）
  6. 設定頁（展示主題與三語切換）
- 已完成（英文，1920×1080）：`docs/store/assets/` 的 `01-snip.png`、`02-pin.png`、`03-editor.png`、`04-settings.png`。
  由 `scripts/draw-store-scene.py` 畫出虛構的桌面，再由 `StoreScreenshotTests` 把程式自己的視窗畫上去，指令寫在該腳本開頭；
  畫面裡沒有任何人的真實桌面。介面改版後重跑一次再換圖。錄影與翻譯的畫面還沒有。

## 6.1 Windows App Certification Kit（2026-12-29）

以要上傳的 `.msix` 測試（`appcert test -appxpackagepath`，需系統管理員；先移除已註冊的測試版，先備份其 `LocalState`）：24 項中 22 項通過，必要項目沒有失敗。「封鎖的可執行檔」是選用項目，列的是 .NET、Avalonia 與 llama.cpp 會啟動其他程式的 API；DPI 警告之後已在 `app.manifest` 宣告。對解開後註冊的資料夾測試（`-packagefullname`）會出現工具本身的錯誤，結果不算數。

## 7. 年齡分級（IARC 問卷）建議答案

全部「否」：無暴力/性/賭博內容、無使用者生成內容分享、無位置分享、無個資蒐集、
無站內購買、不提供無限制網路瀏覽 → 預期分級 3+/E。
（註：app 會存取網際網路下載更新與模型——問卷「app 是否能存取網際網路」答**是**。）

## 8. 產生套件

- **發版時自動產生**：`release.yml` 會多做一個 `GimmeCapture_Store_<版本>.msix`，放在該次執行的 `microsoft-store`
  成品（保留 90 天），不會放到 GitHub Release，因為未簽章、使用者無法安裝。
- **本機產生**：先 `dotnet publish`，再 `scripts/build-msix.ps1 -SourceDir <發佈資料夾>`，輸出在 `artifacts/msix`。
- 檔名帶 `_TestIdentity` 表示 `store-identity.json` 還沒填，**不能上傳**。
- **版本號**：Store 不接受 0 開頭，所以第一碼加 1（0.78.0 → 1.78.0.0，1.0.0 → 2.0.0.0）。程式裡顯示的仍是原本版本。

提交前在 Windows 上實測（套件要先裝得起來：開發人員模式，或自簽後信任該憑證）：

1. 安裝、更新到較新版本（設定和模型要還在）、解除安裝。
2. 熱鍵、截圖、錄影（含系統音、麥克風、網路攝影機）、模型下載、翻譯。
3. 開機啟動：在程式裡打開後重新登入，應只出現在系統匣；在工作管理員停用後，設定頁要顯示提醒。
4. 釘選圖片「複製為檔案」後貼到其他程式；從擷取歷史拖曳到檔案總管。
5. 切換「軟體繪圖」後的重新啟動。
6. Windows App Certification Kit。

## 9. 提交流程速查

Partner Center → Apps and games → GimmeCapture → Start submission：
Pricing（Free/全市場）→ Properties（類別/系統需求/隱私 URL）→ Age ratings（§7）→
Packages（上傳 `.msix`）→
Store listings（§3–5 三語 + §6 資產）→ Submit。

`runFullTrust` 的用途說明（提交時會問）：
> GimmeCapture is a desktop (Win32/.NET) screen-capture tool. It needs full trust to register global hotkeys, capture
> the screen and system audio, show always-on-top overlays over other windows, and save files where the user chooses.
