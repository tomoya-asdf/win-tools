# 開発・検証

Windows x64 と .NET 10 SDK で `Build-WinTools.bat` を実行します。ランチャーと検索エンジンを `bin/` に発行し、ランチャーのスモークテストを実行します。GitHub Actions は検索のスモークテストも実行します。

更新後は、通常起動と連続起動、トレイからの復帰と終了、サインイン時の起動、非表示中の履歴取得、旧設定の移行、一覧出力、空にする操作のキャンセルを確認します。削除テストには専用の空きフォルダを使用してください。

旧テンプレートが Git に残っている場合は、`git rm --ignore-unmatch -- tools/excel-macros/FileInventory.xltm tools/excel-macros/SheetInventory.xltm` で削除します。独自マクロは削除しません。業務資料・履歴・設定バックアップはコミットしません。
