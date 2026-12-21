# 影音接播 ＆ 音樂讓路（Media Handoff）

![Chrome / Edge](https://img.shields.io/badge/Browser-Chrome_%2F_Edge_(MV3)-4285F4?logo=googlechrome&logoColor=white)
![Windows](https://img.shields.io/badge/Windows-MusicYield_(C%23)-0078D6?logo=windows&logoColor=white)
![Local Only](https://img.shields.io/badge/Privacy-100%25_Local-10B981)

> **聽歌聽到一半突然點開影片、開遊戲或有人打電話來？這個專案會在其他聲音出現時自動暫停音樂，等對方安靜或影片播完後再從原進度無縫接播！**

![影音接播與音樂讓路雙層運作架構](docs/overview.png)

## 兩個工具一次搞定所有情境

| 工具 | 適用範圍 | 怎麼運作 |
| --- | --- | --- |
| **瀏覽器擴充功能「影音接播」** | Chrome 與 Microsoft Edge 內的不同分頁 | 自動辨識 YouTube Music（一般 YouTube 分頁也可一鍵指定為音樂）；其他分頁開始播有聲影片就暫停音樂，影片暫停、播完或關閉後接播，並略過靜音影片。 |
| **Windows 小程式「音樂讓路（`MusicYield.exe`）」** | 整台電腦的跨軟體聲音 | 只要遊戲、Discord、LINE 通話、本機播放器或系統通知音出聲超過 0.03 秒就暫停音樂，安靜 0.4 秒後自動續播；**絕不會誤停你正在看的影片**，誤判循環 2 次還會自動學習避開。 |

```mermaid
flowchart LR
    subgraph B["瀏覽器內（Chrome / Edge 擴充功能）"]
        V1["影片分頁開始播放
(非靜音)"] -->|"自動暫停"| M1["音樂分頁
(YouTube Music / 指定分頁)"]
        V1 -->|"暫停 / 播完 / 關閉"| M1
    end
    subgraph W["整台 Windows（系統匣程式 MusicYield）"]
        S2["遊戲 / 通話 / 播放器 / 通知音
持續 > 30ms"] -->|"透過 SMTC 暫停"| M2["背景音樂軟體
(Spotify / YT Music 等)"]
        S2 -->|"安靜達 400ms"| M2
    end
```

兩者可以同時開啟、互不打架；所有設定與狀態皆留在本機。

## 安裝

1. [下載安裝用 ZIP](https://github.com/baka2496/media-handoff/releases/latest/download/media-handoff.zip)，右鍵選「解壓縮全部」。
2. 在 Chrome 的網址列輸入 `chrome://extensions`，或在 Edge 輸入 `edge://extensions`。
3. 打開「開發人員模式」，點「載入未封裝項目」或「載入解壓縮的擴充功能」。選取剛解壓縮的資料夾，也就是打開後能直接看見 `manifest.json` 的那一層。可以從檔案總管複製這個資料夾的路徑，再貼到選取視窗的網址列。
4. 重新整理已開著的音樂和影片分頁。可以從工具列的擴充功能選單釘選「影音接播」。

從這個儲存庫取得原始碼時，選取 `extension` 資料夾即可載入。

## 使用

- **YouTube Music** 會自動辨識。用一般 **YouTube** 聽歌時，在音樂分頁點「影音接播」，打開「將此分頁當作音樂」。換到新的音樂分頁或重開瀏覽器後，請再指定一次。
- 音樂只會在其他影片都停下後接播。擴充功能只接播由它暫停的音樂，並略過播放器設為靜音的影片。
- 想暫時停用時，關閉「自動暫停與接播」。
- 工具列圖示顯示 `!` 時，點開面板查看是播放中的分頁未連線，還是音樂沒有成功暫停。重新整理未連線的分頁後，可以按「重新檢查」。

## 適用範圍與網站權限

支援使用標準 HTML 音訊及影片播放器的網頁。少數自訂播放器可能不適用。如果瀏覽器擋下自動接播，回到音樂分頁按播放即可。

擴充功能透過網站存取權限讀取播放器的播放狀態，並操作暫停與播放。分頁狀態與設定都保留在本機瀏覽器。


## 電腦上任何聲音都暫停音樂（Windows 小程式「音樂讓路」）

擴充功能只看得到瀏覽器分頁。想要**電腦上其他程式一出聲**（遊戲、Discord、LINE 通話、影片播放器、Windows 通知音……）就暫停音樂，另外執行 `windows` 資料夾裡的「音樂讓路」：

1. 在 `windows` 資料夾對 `build.ps1` 按右鍵 →「用 PowerShell 執行」。它會用 Windows 內建的編譯器產生 `windows\bin\MusicYield.exe`，不用另外安裝東西。
2. 打開 `MusicYield.exe`，工作列右下角會出現藍色 ♪ 圖示（可能收在 ^ 裡）。
3. 點圖示打開選單，可勾「開機時自動執行」。

運作方式：

- 音樂 = Windows 媒體控制中**最先開始播放**的那個（YouTube Music、Spotify、媒體播放器等都可以）。播放器回報為「影片」的（例如媒體播放器播影片）**不會被當成音樂，也不會被暫停**。
- 影片（或其他媒體）播放中，音樂保持暫停，影片中間安靜也不會冒出來；影片暫停或播完 0.4 秒後才接播。
- 其他程式出聲超過 0.03 秒 → 暫停音樂；安靜 0.4 秒 → 從原處接著播（每 0.01 秒檢查一次）。只接播由它暫停的音樂。
- 暫停期間你自己按了播放，它就不再干涉，等那段聲音結束才恢復偵測。
- 音樂在 Chrome 時，Chrome 自己其他分頁的影片由擴充功能處理；兩者可以一起用。
- 圖示顏色：藍色 = 待命／監聽中，橘色 = 已暫停音樂，灰色 = 已停用。

設定（選單「打開設定檔」，存檔就生效）：

| 設定 | 預設 | 意思 |
| --- | --- | --- |
| `min_sound_ms` | 30 | 其他聲音持續多久才暫停（毫秒） |
| `resume_after_ms` | 400 | 安靜多久才接播（毫秒） |
| `peak_threshold` | 0.01 | 音量門檻，越小越敏感 |
| `include_system_sounds` | true | Windows 通知音也要暫停 |
| `ignore_processes` | 空 | 不理會的程式，例如 `discord,teams` |
| `music_apps` | 空 | 指定哪個是音樂，例如 `spotify` |

如果某個播放程式的聲音被誤當成「其他聲音」（一直暫停又接播），音樂讓路會在循環 2 次後自動學會，記在 `windows\bin\learned.txt`，之後不再誤判。想讓它忘記，刪掉那一行即可。

出問題時看選單「查看紀錄」。
