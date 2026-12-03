# パペット変形改（YMM4PuppetKai）ソース一覧

- 版：**v1.2.0**（2026-12-04。YMM4 v4.58.0.0 の .NET 11 への移行に合わせて .NET 11 向けにビルド。機能は v1.1.1 と同じ。YMM4 v4.58.0.0 以降が必要（v4.57.0.1 以前は v1.1.1）。YMM4 上での確認待ち。v1.1.1 までは YMM4 上で確認済み。v1.1.1 から変わったのは `build/Common.props`（新規）・`Directory.Build.props`・csproj 3つ・`README.md`・`dist/README.txt`）
- ユーザーのパソコンの git のフォルダー（`Documents\YMM関係\YMM4PuppetKai\`、GitHub の tebasaki-bsg/YMM4PuppetKai）と同じ内容です（仕様書の写しはそちらでは `docs/`）。
- この `claude/source/YMM4PuppetKai/` 以下は、いちばん新しくビルドした版のソースです。ビルドするたびに丸ごと入れ替えます（古い版は残しません）。フォルダの形は作業用のフォルダと同じです。
- 仕様書は Claude Docs の「パペット変形改（YMM4）仕様書（たたき台）」が正本です。このプロジェクトには写しを `claude/specs/YMM4PuppetKai-仕様書.md` に置いています。
- 入れていないもの：
  - テスト用の手の画像の α（`tests/PuppetKai.Tests/hand_mask.raw`、560×600 の 8bit、336,000 バイト）。バイナリなので入れていません。テストの `--bench` と `--tol` で使います（ふつうのテストには不要）。
  - `nuget.config`（作業環境用。パッケージの取得先を空にしているだけ）、ビルドで作られるもの（bin・obj・tests/out・.ymme）。
  - 開発ノート（正本はプロジェクトの `claude/ymm4-plugin-notes.md`）。
- `Directory.Build.props` は各自の設定ではなく、言語の版・Nullable・unsafe の共通設定と `build/Common.props`（.NET の版 `PuppetKaiDotNetVersion`。今は 11.0）の読み込みなので入れています。YMM4 のフォルダは csproj の `YMM4DirPath`（ビルドのときに `-p:YMM4DirPath="C:\YMM4\"` で渡す。末尾の `\` を忘れずに。v1.2.0 から既定値はなく、渡さないとエラー）。ビルドには .NET 11 の SDK が要ります。
- ビルド：`dotnet build src/YMM4PuppetKai/YMM4PuppetKai.csproj -c Release -p:YMM4DirPath=…`（Linux でも可。WPF の DLL も YMM4 のフォルダから参照）。できた DLL と `dist/` の txt を `YMM4PuppetKai/` フォルダに入れて zip にし、拡張子を `.ymme` にします。
- テスト：`dotnet run --project tests/PuppetKai.Tests -c Release`（54 件。YMM4 に依存しない計算部分 `PuppetKai.Core`）。
- `README.md` は GitHub のリポジトリのトップに出る説明（利用者向けの説明と開発者向けのビルド方法）。配布物の説明は `dist/README.txt`。`LICENSE`・`THIRD-PARTY-NOTICES.md` はリポジトリのトップ用（高速PSD図形と同じ位置）で、`dist/` の txt は同じ内容の配布物用。
- 構成：`PuppetKai.Core`（輪郭・網目・MLS・ARAP・ボーン。YMM4 に依存しない）を、`YMM4PuppetKai.csproj` がソースのまま取り込み、DLL を1つにしています。

## ファイル（SHA-256 の先頭12文字）

| ファイル | 大きさ（バイト） | SHA-256 |
|---|---:|---|
| `Directory.Build.props` | 347 | `81e5a6bd9d8b` |
| `build/Common.props` | 809 | `eccf2ba2961c` |
| `LICENSE` | 1065 | `ef29adbac208` |
| `README.md` | 16083 | `11b4894af660` |
| `THIRD-PARTY-NOTICES.md` | 1986 | `f0b696c68833` |
| `dist/LICENSE.txt` | 1089 | `e5c155c2603a` |
| `dist/README.txt` | 10337 | `fb544fc71210` |
| `dist/THIRD-PARTY-NOTICES.txt` | 967 | `712428a8edd6` |
| `src/PuppetKai.Core/AlphaOutline.cs` | 15505 | `abbe4caa9825` |
| `src/PuppetKai.Core/ArapSolver.cs` | 15649 | `fef6ae7e2fdb` |
| `src/PuppetKai.Core/BandCholesky.cs` | 10012 | `f85b672ba159` |
| `src/PuppetKai.Core/Delaunay.cs` | 8585 | `2143b78f274b` |
| `src/PuppetKai.Core/DrawOrder.cs` | 6700 | `ad9b97d73678` |
| `src/PuppetKai.Core/MeshBuilder.cs` | 15313 | `73fb13695dbe` |
| `src/PuppetKai.Core/Mls.cs` | 5422 | `4ed8159eee50` |
| `src/PuppetKai.Core/PuppetDeformer.cs` | 7613 | `1ece560b21c1` |
| `src/PuppetKai.Core/PuppetKai.Core.csproj` | 200 | `a83c2a7d2b24` |
| `src/PuppetKai.Core/PuppetMesh.cs` | 8488 | `255e79a31c38` |
| `src/PuppetKai.Core/Rig.cs` | 5749 | `6d31d41c1c87` |
| `src/YMM4PuppetKai/KaiCanvas.cs` | 41089 | `b473ed0b9507` |
| `src/YMM4PuppetKai/KaiEditor.cs` | 36721 | `6deab809b19a` |
| `src/YMM4PuppetKai/KaiLog.cs` | 752 | `1c458a999224` |
| `src/YMM4PuppetKai/KaiMeshEffect.cs` | 9140 | `c7718acda9ed` |
| `src/YMM4PuppetKai/KaiProcessor.cs` | 14758 | `ee22bd6e50b9` |
| `src/YMM4PuppetKai/KaiStats.cs` | 3717 | `cd7b124a757c` |
| `src/YMM4PuppetKai/Models.cs` | 12771 | `4fade0ce5662` |
| `src/YMM4PuppetKai/PuppetKaiEffect.cs` | 4939 | `db000e19f3a0` |
| `src/YMM4PuppetKai/Shaders/MeshPS.hlsl` | 288 | `e82d764f8054` |
| `src/YMM4PuppetKai/Shaders/MeshVS.hlsl` | 1021 | `fb506a4af76b` |
| `src/YMM4PuppetKai/YMM4PuppetKai.csproj` | 3181 | `ad518e11457e` |
| `tests/PuppetKai.Tests/Program.cs` | 34782 | `77c2eb4f44fc` |
| `tests/PuppetKai.Tests/PuppetKai.Tests.csproj` | 294 | `9a0137c7c8c8` |
