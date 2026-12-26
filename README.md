# PSP Video Converter

PlayStation Portable (PSP) 実機で再生できる MP4 動画および XMB 用サムネイル (`.THM`) を簡単に作成できる Windows デスクトップアプリ（WPF / C#）です。

> A modern dark-themed Windows desktop utility to convert videos into Sony PlayStation Portable (PSP) compatible MP4 + `.THM` thumbnail files using FFmpeg.

## 主な機能 / Features

- **ドラッグ＆ドロップ / フォルダ一括追加** による複数動画のバッチ変換
- **PSP 実機互換の H.264 / AAC-LC エンコード**
  - 解像度: `480×272`（PSP ネイティブ解像度）
  - 映像: H.264 Main Profile Level 3.0（旧 FW 向け Baseline Profile Level 3.0 切替対応）
  - 実機互換オプション: `yuv420p` / `bframes=0` / `weightp=0` / `b-pyramid=none` / `ref=3` / `+faststart`
  - 音声: AAC-LC / 48 kHz / ステレオ（96 / 128 / 160 kbps）
- **4つのアスペクト比モード**
  - 自動（16:9 は全画面、4:3 や縦動画は黒帯で比率維持）
  - 比率維持（レターボックス）
  - 全画面フィット（480×272）
  - 中央クロップ
- **XMB 用サムネイル (`.THM`) 自動生成**（160×120 JPEG）
- **PSP スピーカー向け音量正規化**（FFmpeg `loudnorm`）
- **PSP ドライブ自動検出**: USB 接続中の PSP / メモリースティックの `VIDEO` フォルダをワンクリックで出力先に設定
- **ファイル名モード**: `元の名前_PSP.mp4` / 元の名前のまま / 旧 FW `MP_ROOT` 向け `MAQ00001.MP4`

## 動作環境 / Requirements

- Windows 10 / 11
- .NET Desktop Runtime / SDK（.NET 11）
- [FFmpeg](https://ffmpeg.org/)（`ffmpeg.exe` / `ffprobe.exe`）
  - PATH または WinGet インストール先から自動検出されます（アプリ右上から手動指定も可能）
  - 未導入の場合: `winget install Gyan.FFmpeg`

## ビルドと起動 / Build & Run

```powershell
dotnet build -c Release
.\bin\Release\net11.0-windows\PspVideoConverter.exe
```

## PSP への転送方法

1. 変換された `.mp4` と `.THM` ファイルを、PSP のメモリースティック直下にある `VIDEO` フォルダ（`ms0:/VIDEO/`）へコピーします（アプリ右上の「PSPドライブ検出」で直接出力先に指定することもできます）。
2. PSP のホーム画面（XMB）の **ビデオ → メモリースティック** から再生できます。

## License

MIT License — see [LICENSE](LICENSE).
