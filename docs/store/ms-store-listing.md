# Microsoft Store 上架資訊包（GimmeCapture）

為 Partner Center 提交準備的全部材料：逐欄位文案（en-US / zh-TW / ja-JP）、資產清單、
分級問卷建議、技術資料與提交步驟。隨版本更新「What's New」即可重複使用。

---

## 0. 帳戶與前置（一次性）

1. 到 <https://partner.microsoft.com/dashboard/registration> 註冊**個人開發者帳戶**
   （一次性 US$19，無年費）。發行者顯示名稱建議用 `HouseAlwaysWin`。
2. 在 Partner Center「Apps and games」→ **Reserve a product name**：`GimmeCapture`。
3. 隱私政策 URL（商店必填，app 有網路功能）：
   `https://github.com/HouseAlwaysWin/GimmeCapture/blob/main/PRIVACY.md`

## 1. 提交路線（二選一）

| | A. MSIX 打包（**建議**） | B. Win32 安裝檔 URL |
|---|---|---|
| 簽章 | **微軟代簽**，安裝無 SmartScreen 警告 | 不代簽，exe 維持未簽章 |
| 更新 | 商店自動更新 | 沿用 app 內建更新器 |
| 工程 | 需 MSIX 打包（見 §6 待辦） | 零改動，填現有安裝檔 URL |
| 安裝檔欄位 | 上傳 .msixupload | URL + 靜默參數 `/VERYSILENT /NORESTART`（Inno；`PrivilegesRequired=lowest`，符合「無需提權」要求） |

路線 B 可先上架搶時程，之後換成 MSIX 更新即可。安裝檔 URL 必須指向**固定版本**資產，例：
`https://github.com/HouseAlwaysWin/GimmeCapture/releases/download/v0.77.0/GimmeCapture_Setup_0.77.0.exe`

## 2. 商店屬性

- **Category**: Utilities & tools（替代：Productivity）
- **Pricing**: Free；Markets：全部
- **System requirements**: Windows 10 version 2004 (build 19041) 以上、x64；
  建議 8 GB RAM（AI 模組另需磁碟空間，依模組 5 MB–2.5 GB）
- Copyright: `© 2026 HouseAlwaysWin — GPL-3.0`（源碼：repo 連結）
- Website / Support contact: repo 首頁 / repo Issues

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
- **機能条列**: en-US 1–11 を翻訳。
- **検索キーワード**: `スクリーンショット` / `画面録画` / `画面翻訳` / `OCR` / `GIF` /
  `動画圧縮` / `ピン留め`

## 6. 資產清單（需在 Windows 上產出）

- **Store logo 1:1** PNG（提交 2160×2160 或 1080×1080；可由 `scripts/draw-app-icon.py` 的
  來源圖輸出大尺寸版）。
- **螢幕截圖**：至少 1 張、建議 6 張，PNG 1920×1080。建議畫面（三語各一套最佳，至少英文）：
  1. Snip 框選中（工具列展開、放大鏡可見）
  2. 錄影中（工具列 + 音量表 + 按鍵顯示 + 網攝 PiP）
  3. 翻譯覆蓋（原文→譯文疊層）
  4. 釘選視窗（圖＋影片各一浮在桌面）
  5. 壓縮編輯器（時間軸、裁切）
  6. 設定頁（展示主題與三語切換）
- 截圖存到 `docs/store/assets/`（gitignore 不擋 PNG 的話可入 repo 備查）。

## 7. 年齡分級（IARC 問卷）建議答案

全部「否」：無暴力/性/賭博內容、無使用者生成內容分享、無位置分享、無個資蒐集、
無站內購買、不提供無限制網路瀏覽 → 預期分級 3+/E。
（註：app 會存取網際網路下載更新與模型——問卷「app 是否能存取網際網路」答**是**。）

## 8. MSIX 路線的後續工程（backlog，走路線 B 可暫跳過）

1. `dotnet publish` 產出 + MSIX 打包（Windows Application Packaging 或 `MakeAppx`），
   identity 用 Partner Center 保留名稱核發的 `Package/Identity`。
2. **Store build 停用內建自動更新**（新 build flag；商店政策禁止繞過商店更新）。
3. 開機自啟由 Run key 改為 MSIX `StartupTask`。
4. 驗證 per-user 資料路徑在 MSIX 虛擬化下仍正確（`%LOCALAPPDATA%\GimmeCapture`）。

## 9. 提交流程速查

Partner Center → Apps and games → GimmeCapture → Start submission：
Pricing（Free/全市場）→ Properties（類別/系統需求/隱私 URL）→ Age ratings（§7）→
Packages（路線 A 上傳 .msixupload；路線 B 填安裝檔 URL + `/VERYSILENT /NORESTART`）→
Store listings（§3–5 三語 + §6 資產）→ Submit。首次審核通常 1–3 個工作天。
