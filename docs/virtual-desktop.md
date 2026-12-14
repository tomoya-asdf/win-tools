# 仮想デスクトップ互換性 (v2.9.0)

- `tools/launcher/native/Features/Workspaces/WorkspaceDesktop.cs`: 公式 IVirtualDesktopManager、EnumWindows、WINDOWPLACEMENT。所属不明・固定窓は単一所属と扱わない。
- `tools/launcher/native/Features/Workspaces/VirtualDesktopControl.cs`: 親側ファサード。Helper IPC、5秒期限、直列化、Explorer 世代別キャッシュ、操作別状態、診断。
- `tools/launcher/native/Features/Workspaces/VirtualDesktop/`: OS ビルド + UBR による ABI 選択、Helper 側 COM ABI、読取による変更後の照合、管理・手動再判定・診断出力。
- 非公開 COM 呼び出しは `tools/launcher/native/Features/Workspaces/DesktopHelper.cs` の Helper プロセス内に限定。

| OS | 非公開 API |
|---|---|
| 22631.3085+ | 23H2 ABI 候補 |
| 26100 | 24H2 ABI 候補 |
| 26200 | 24H2 ABI 候補、変更は環境単位の試験許可制 |
| 26300.9550+ | 24H2 ABI 試験候補、変更は環境単位の試験許可制 |
| 26100 以上の未登録ビルド | 既定は公式のみ。手動で Modern ABI 試験を選択可能 |
| その他 | 無効（公式機能のみ） |

実機未検証。既知ビルドでも累積更新で ABI が変わる可能性がある。読取成功は変更の保証ではない。未知ビルドへの自動フォールバックはしない。手動試験では初期検査の FindDesktop 呼び出しを避ける。GUID/読取成功は変更の安全性を保証しない。異常終了・重大 COM エラー後は同じ Explorer 世代で private API を隔離する。重大障害は保存し、Explorer/Win Tools の再起動後に手動再判定する。タイムアウトした変更では読取照合を試みるが再実行しない。自動ロールバックによる削除は廃止。

`WorkspaceDesktops.json` の空 GUID は作成結果不明を表す。確定 GUID は直ちに保存し、名前/切替に失敗しても保持する。既存形式は変更しない。`Workspaces.json` の配置に任意の `Minimized` を追加（旧設定は false）。明示的な許可なく別デスクトップの窓を再利用しない。固定・昇格・UWP/特殊ウィンドウには制約がある。カードはシェルへの登録を優先しタスクバーにも表示する。

非公開 API が無効でも登録済みワークスペースは検索・設定可能。明示確認後、専用デスクトップを作成しない通常起動が可能（監視・配置・重複防止・終了なし）。既存 GUID は変更しない。

## 互換性キャッシュ

`%LOCALAPPDATA%/WinTools/DesktopCompatibility.json` に OS バージョン、UBR、OS/プロセスアーキテクチャ、Explorer と twinui.pcshell.dll のファイルバージョン、ABI スキーマ番号、試験許可、操作別の最終結果、重大障害を保存。環境が一致する場合だけ許可を再利用し、各セッションで読取検査を行う。過去の成功は診断の履歴であり、現在の操作状態を Available にしない。環境が変わったら再確認・再許可する。環境情報が取れない場合は許可を保存しない。ABI 定義変更時はスキーマ番号を更新する。

未登録ビルドは「デスクトップ管理」で「未登録ビルドを試験」を実行し、読取確認後に「作業ワークスペースの管理」へ戻って「試験操作を許可」を選ぶ。同じ画面の「試験操作を解除」で許可と未登録ビルドの試験設定を取り消せる。試験にはリスクがあり、既存 ABI が変更された場合は EXE 更新が必要。

## 参照

- [Microsoft KB5121794](https://support.microsoft.com/ja-jp/servicing/os/windows-11/2026/09/kb5121794-feature-update-to-windows-11-version-26h2)（共通システムファイル）、[waku architecture](https://github.com/JanDeDobbeleer/waku/blob/main/docs/architecture.md)（26300 ARM64 の読取スロット報告）、[Frametop](https://frametop.github.io/frametop/docs/remote-displays.html)（26300 の移動報告）。全変更操作の互換性を保証しない。
- [Microsoft IVirtualDesktopManager](https://learn.microsoft.com/ja-jp/windows/win32/api/shobjidl_core/nn-shobjidl_core-ivirtualdesktopmanager)
- [MScholtes 23H2](https://github.com/MScholtes/VirtualDesktop/blob/master/VirtualDesktop11.cs)、[24H2](https://github.com/MScholtes/VirtualDesktop/blob/master/VirtualDesktop11-24H2.cs)（ABI 定義の比較）
- [WindowAnchor](https://github.com/marvintrvl/WindowAnchor)、[SylphyHornPlus](https://github.com/hwtnb/SylphyHornPlus)（機能・設計の参考）

外部コード本体やバイナリは取り込まない。ABI の GUID/スロット情報を参照し既存 MIT コードを改修。

## 検証

`Build-WinTools.bat` と `--self-test`（実機 COM を変更しない IPC/ビルド判定/モック照合/旧設定試験）。実際の COM 結合試験は [Workspace-Manual-Test.md](../tests/launcher/Workspace-Manual-Test.md) を参照。SDK・Windows がない作業環境では実行していない。
