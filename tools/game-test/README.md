# 実ゲーム回帰テスト

固定ケースによる回帰、検証版の配置、結果の判定、配置前の状態への復元を扱います。[正式ビルドの前提](../CustomBuildLocal/README.md)に加え、[必要な版のUMM](../../README.md#必要なもの)を導入済みのSolastaが必要です。リポジトリのルートでPowerShellを開き、以下の`$game`を実際のインストール先へ変更して実行します。パス表記は[ツール共通の規約](../README.md#パス表記)に従います。

## 診断とビルド

```powershell
$game = 'D:\Games\Solasta'
& .\tools\game-test\Test-GameTestEnvironment.ps1 -GameExePath "$game\Solasta.exe"
$build = & .\tools\game-test\New-GameTestBuild.ps1 -GameExePath "$game\Solasta.exe"
```

`TargetCommit` は実在するコミットへ解決し、現在の `HEAD` と一致することを要求します。ビルド対象はそのコミットに作業ツリーの変更を重ねた内容です。別コミットを確認する場合は、そのコミットのチェックアウトで実行します。

ビルドは[正式ビルド](../CustomBuildLocal/README.md)を呼び、成果物を検証ごとの証跡フォルダにある `Stage/SolastaUnfinishedBusiness/` へ複製して、全ファイルのハッシュを記録します。`Stage/` など実行ごとの入出力パスは、その証跡フォルダが基準です。同一内容のファイルは完成済みの直前 Stage と hardlink で共有します。変更は元ソースへ加え、再ビルドしてください。

別のビルドを作成した後も、保存済みのビルドを指定して再検証できます。実行前後に、指定した `Stage/` の内容を `Build.json` と照合します。

`New-GameTestBuild.ps1 -ReuseVerifiedBuild` は、ソース、ゲーム、ビルド入力、正式出力が直近の成功記録と一致した場合に、そのビルドの保存先を返します。

配布ZIPのハッシュは `Build.json` に記録し、証跡への重複コピーは省きます。ZIPも証跡へ残す場合は `New-GameTestBuild.ps1` に `-KeepPackageArchive` を追加します。

`Build.json` にブランチ、対象コミット、ステージ済み差分、作業ツリー差分、変更ファイル、ゲーム・UMM DLL、wrapper、runtime patch、成果物の識別情報を保存します。`tools/` は製品ソースの識別から除き、ビルド入力とテストツールをそれぞれのハッシュで記録します。ビルド中のソース変更、実行時のソース・ゲーム DLL・ステージングの不一致は中断理由になります。

テスト基盤を変更した場合は、`& .\tools\game-test\Test-GameTestContracts.ps1`で停止ガード、終了処理、証跡整理の安全性を検証します。ゲームや設定は変更せず、結果は`tools/game-test/artifacts/`へ保存します。`-SkipProcessLifecycle`は子プロセスの終了・待機の検証を省略します。

## ケースを固定する

```powershell
$save = '<検証に使うセーブの絶対パス>'
$case = & .\tools\game-test\New-GameTestCase.ps1 `
    -SavePath $save -SettingsFile "$game\Mods\SolastaUnfinishedBusiness\Settings.xml" `
    -OutputDirectory .\tools\game-test\Cases\save-move -LoadedPartyCount 1
```

新しい `OutputDirectory` に UB 設定とネイティブ設定を固定し、セーブ原本のハッシュをケースへ記録します。実行時にはセーブを証跡内へ複製します。通常のセーブ・キャラクター出力先とクラウド書き込みは、固定プローブが一時的に隔離します。

JSON の主要項目は次のとおりです。

| 項目 | 内容 |
| --- | --- |
| `schemaVersion`, `id`, `adapter` | 形式、ケース名、固定adapter名 |
| `initialState` | セーブと設定の絶対パス、SHA-256 |
| `operation` | 操作種別、`actorSource`（`party` / `guest`）、その一覧内のインデックス、画面操作待ち、`verifyFocusLoss`（既定 `false`）。`move`では移動量も指定 |
| `expected` | 人数、ユーザーロケーション、探索状態の期待値 |
| `observation.enabled` | adapterが所有する読み取り観測。`save-smoke` は `false` |
| `timeoutSeconds` | 起動から検証完了までの上限。`save-smoke` は30～1800秒、ほかは15～1800秒 |
| `nativeContentInputs` | プローブに複製する `UserContent` と `TempSessionData` の配列。省略時は両方、`[]` は設定のみ |

移動は各軸3マス以内の整数です。

`actorSource` を省略したケースは `party` として扱います。`guest` はロード済みのゲスト一覧を使います。

共通の `save-smoke` はセーブ読込と通常移動を担当します。個別機能の観測、期待値、作成時の既定値は`tools/game-test/Scenarios/`のローカル入口が所有します。ローカル入口は `-ScenarioAdapter`、`-ScenarioSource`、`-ScenarioType`、`-ScenarioValidator`、`-ScenarioObservation` をCLI引数で明示します。ケースのadapter名と観測有無がこの指定と一致することを要求し、JSONからソースや型、メソッドを選ぶ機能は設けません。

セーブを使わないローカル入口は `-ScenarioSaveScenario $false` を明示し、操作と期待値を固定したvalidatorで検証します。同じケースを必須検証で使う場合は、検証設定の `native.saveScenario` を `false` にします。

追加のコンパイル参照DLLは `-ScenarioReferencePath` で明示し、原本のパス・SHA-256と保存コピーを実行記録に残します。

移動以外の操作は、ローカル入口で固定した`IActionOperation`を`RunScenario`へ渡します。`Kind`とケースの`operation.kind`を一致させ、操作固有の入力はローカルvalidatorで検証します。`Execute`はメインスレッドで通常のゲーム処理を実行し、前提不足は`BlockedConditionException`、取得できた期待値との不一致は渡された`check`で報告します。`IActionObservation`は操作前後の読み取りに使います。共通入口がセーブの読込、操作区間の記録、画像取得、終了と復元を担当し、各adapterの`Dispose`は成功・失敗の両方で呼ばれます。

ロード後の準備に召喚が必要なケースは、`-SetupPowerName '<所持能力の完全名>'` を指定して作成します。準備用の使用者は `-SetupActorSource`（既定 `party`）と `-SetupActorIndex`（既定 `0`）、召喚位置は `-SetupPositionOffset`（既定 `@(1,0,0)`）、召喚後のゲスト総数は `-SetupExpectedGuestCount`（既定 `1`）で固定します。

JSON の `initialState.setup` は任意です。対応する準備は、所持する主動作・位置指定の召喚能力を1回使う `use-power` です。使用回数、位置の可視性・射程・配置条件、効果成立と消費、ゲスト総数を確認してから `operation` の移動へ進みます。`-SetupPowerName` を省略したケースでは、この準備を実行しません。

## 明示配置と実行

ゲームを終了してから実行します。

```powershell
$run = & .\tools\game-test\Invoke-GameTest.ps1 `
    -CasePath $case -BuildDirectory $build -GameExePath "$game\Solasta.exe" `
    -AuthorizedGameDirectory $game -Deploy -Launch
```

入力だけを確認する場合は `-Deploy -Launch` を省き、`-ValidateOnly` を指定します。

表示寸法を調べる場合は`-ObserveDisplay`を追加します。既定は無効です。メインスレッドでScreen、Camera、Canvas、FSRの実寸と設定値を読み、`Runtime-Display.jsonl`へ保存します。

通常の回帰テストは、マウス・キーボードを使わず、非入力のWindowsデスクトップでGPU描画と固定ケースのネイティブアクションを実行します。ホストのデスクトップは切り替えません。デスクトップ・前面アプリ・GPU・フレームの照合は[実行基盤の観測仕様](../runtime-verification/README.md#実行デスクトップと観測)に従い、必須情報の取得失敗やゲームの前面化は `BLOCKED` とします。

Unityの実フォーカス喪失は、OS入力の非占有と別に検証します。`verifyFocusLoss=false`のセーブ回帰は、実フォーカス喪失を検証しません。ケース作成時に`-VerifyFocusLoss`を指定すると、同じ非入力デスクトップ・同じゲームスレッド内に一時ウィンドウを作り、`SetActiveWindow`でそのウィンドウをアクティブにします。実行前後にPID・スレッド・デスクトップ・`UOI_IO`とactive/focus HWNDを照合します。最大3秒で実際のフォーカス喪失通知と`Application.isFocused=false`を確認し、ゲームウィンドウを非アクティブのまま再表示してからアクションへ進みます。描画寸法と非フォーカス中の進行も確認し、条件を満たさなければ`BLOCKED`です。

配置前に変更対象ファイル、UB 設定プロファイル、UMM 設定を退避します。ゲームが終了している間だけ、明示したゲームディレクトリへステージングを配置します。ネイティブ設定はケースから[検証用の保存先](../runtime-verification/README.md#検証用ユーザーデータの隔離)へ複製し、元の `UserPreferences.xml` と `PlatformPreferences.xml` は保持します。起動、一時 UMM mod、ログ収集、ゲーム終了は `tools/runtime-verification/Invoke-RuntimeVerification.ps1` に委ねます。

固定プローブがネイティブの移動アクションを1回実行し、開始位置、到着位置、行動終了・中断状態を判定します。Unity のアクセスと画像取得は既存 harness のメインスレッド上で行います。

全画素のRGBが0の画像は採用せず、ケース期限または5秒まで再取得します。採否、画素数、画像ハッシュを記録し、期限内に採用できなければ `BLOCKED` にします。

## 画面操作の受入確認

`-VisualAcceptance` はWindows VMのゲスト内で実行する画面操作の受入確認専用です。ゲームと操作runnerを同じVM内で動かし、ケース・ゲーム・ビルドもVM内のパスを指定します。

VM内の3D描画、画面取得、ゲスト内の入力が利用できることを確認してから、ケース作成時に `-ManualGate -ManualGateTimeoutSeconds 600 -TimeoutSeconds 900` を指定し、VM内で次を実行します。

```powershell
$run = & .\tools\game-test\Invoke-GameTest.ps1 `
    -CasePath $case -BuildDirectory $build -GameExePath "$game\Solasta.exe" `
    -AuthorizedGameDirectory $game -Deploy -Launch -VisualAcceptance
```

ゲームを表示して起動し、ロード後に runtime 証跡へ `GameTest-Ready.json` と `GameTest-Ready.png` を出力して待機します。VMゲスト内で利用できる操作手段で画面取得と入力を確認し、その記録を実行証跡へ保存します。操作を終えたら、同じ runtime 証跡に `continue.json` を作ります。

自動ケースは手動待機なしで進みます。手動待機は1秒からケースの上限まで指定でき、ケース全体の上限には起動・ロード・操作の時間も含まれます。複数の画面操作は同じ待機中にまとめ、確認後に1回だけ続行します。

```powershell
'{"continue":true}' | Set-Content -LiteralPath '<runtime証跡>\continue.json' -Encoding UTF8
```

初期化だけを確認する `startup` adapterは一時harnessを持たないため、`-VisualAcceptance` で実行します。

## Computer Useの操作記録

VMゲスト内でCodex Computer Useを利用できる場合の記録例です。ゲスト内でComputer Use skillの手順に従ってクライアントを初期化し、同じVM内のSolastaのウィンドウを選択します。返却された `sky` と `targetWindow` を使い、ゲスト内のNode REPLで一度だけ記録用セッションを作ります。

```javascript
globalThis.gameUi = await (await import('file:///<VM内のrepo絶対パス>/tools/game-test/ComputerUseSession.mjs')).createComputerUseSession({
  sky, window: targetWindow, evidenceDirectory: '<VM内の今回のartifacts実行証跡>'
});
await gameUi.observe();
```

取得した画像を確認し、次のセルで1操作ずつ実行します。座標は直前の画像から指定します。

```javascript
await gameUi.click({ x: 420, y: 260 });
```

キー操作は `await gameUi.pressKey('Escape');`、スクロールは `await gameUi.scroll({x:420,y:260,scrollY:400});` で記録します。入力後は既定250ミリ秒待ち、新しい画像を1回取得して表示・保存します。各呼び出しの `settleMs` で0～500ミリ秒に調整できます。

`gameUi.directory` に画像と `Operations.jsonl` を保存します。履歴には連番、UTC時刻、入力、直前の画像ID、保存画像のSHA-256を記録します。入力や取得に失敗した場合は `observe()` で画面を確認してから続けます。

## 結果と復元

証跡の保存先は `tools/game-test/artifacts/` です。`-EvidenceRoot` で指定できるのも、この配下に限ります。以下のファイル名・パスは、個々の実行証跡フォルダを基準にしています。

機能別の検証計画では、必須項目の名前と必要な確認件数を指定できます。プローブが出力する項目名・合否のJSONと照合し、項目の欠落、件数不足、失敗、同名レポートの重複を不合格にします。

| ファイル | 内容 |
| --- | --- |
| `Result.json` | `acceptanceScope`、`PASS` / `FAIL` / `BLOCKED` / `ERROR`、理由、復元結果 |
| `Build.json`, `Build.log`, `Environment.json` | ビルド識別情報と実行環境 |
| `InputCase.json`, `Case.json`, `Input/` | 受付ケースと実行用の複製入力 |
| `InputAdapterSources/` | 実行に選んだプローブソースと検証スクリプトの原本。`Result.json` にSHA-256を記録 |
| `Operations.json`, `Runtime/*/GameTest-Operations.jsonl` | 配置・起動とゲーム内操作の履歴 |
| `Runtime/*/*.png`, `Runtime/*/Runtime-Player.log` | 画像と当該起動のログ |
| `Runtime/*/GameTest-Smoke.json`, `HarnessResult.json`, `Probe.log` | 期待値・実測値と項目別結果 |
| `Runtime/*/` のadapter固有JSON | 個別プローブが所有する期待値・実測値 |
| `Runtime/*/Runtime-Desktop.json` | ゲーム自身のデスクトップ名、PID、非入力状態 |
| `Runtime/*/Runtime-Desktop.jsonl` | ゲームのmain threadと所有ウィンドウ、入力状態の継続観測 |
| `Runtime/*/Runtime-Foreground.jsonl` | ホスト側の前面HWND・PID・所有thread、入力デスクトップ |
| `Runtime/*/Runtime-Assembly.json` | 実UB Assembly、UMM ModEntry、元DLL・読込キャッシュ・formal buildのSHA-256とMVIDの対応 |
| `Runtime/*/Runtime-Display.jsonl` | `-ObserveDisplay`で取得した表示寸法、FSR、Canvas、Camera |
| `Runtime/*/Runtime-Execution.jsonl`, `GameTest-Loading.jsonl` | メインスレッドのbatchmode、GPU、フォーカス、時間倍率、フレーム進行、ロード状態 |
| `Runtime/*/GameTest-Captures.jsonl` | 画像の採否、画素数、SHA-256 |
| `Transaction.json`, `Restore.log` | 配置前の状態と復元記録 |
| `Backup/`, `BackupRelease.json` | 復元用の退避と、復元確認後の解放記録 |

`Result.json`の`acceptanceScope`は、実行した検証の範囲を示します。

| `acceptanceScope` | 対象 |
| --- | --- |
| `native-non-occupying-runner` | `verifyFocusLoss=false`のセーブ回帰。OS入力の非占有、通常アクション、必要な描画と復元 |
| `unity-focus-loss` | `verifyFocusLoss=true`のセーブ回帰。通常回帰の条件に加え、実測した非フォーカス中のアクション進行 |
| `native-observation` | セーブ回帰を行わない、固定プローブによる観測 |
| `visual-observation` | `-VisualAcceptance`による実行。通常UI入力の合否は操作と画面の証跡から別に判定 |

scopeは判定結果や必須条件を変更しません。判定項目は次のとおりです。

| 項目 | 観測と判定 |
| --- | --- |
| 実行成果物 | formal buildのDLL SHA-256と、実ゲームプロセスが読み込んだUBの対応。通常回帰で必須 |
| OS入力の非占有 | ホストとゲームの観測を分け、ゲームPID、ウィンドウ、その所有スレッド、デスクトップ、入力状態を対応付ける。通常回帰で必須。API失敗や不明値は非入力の根拠にしない |
| 通常アクション | ゲーム内command serviceの完了コールバック、終了状態、位置、メインスレッドのフレーム進行。保存済みゲームの回帰で必須 |
| Unityの実フォーカス喪失 | 実測した `Application.isFocused` と遷移、非フォーカス中の進行。OS前面アプリの観測と分離する。`verifyFocusLoss=true` のケースで必須 |
| 通常UI入力 | 実際の画面での入力、操作履歴、操作後の表示。`-VisualAcceptance`で確認 |
| 描画 | GPU情報、フレーム進行、非黒画素を持つPNG原本とハッシュ。画像を要求する通常回帰で必須。レイアウトの目視判定は別に記録 |
| 音声 | ネイティブイベントの受理ログと、実際の出音・音質の確認記録 |
| 復元 | 導入前ファイル、設定、セーブ原本のバイト列・更新時刻・属性。配置を伴う実行で必須 |

`PASS` は固定した必須項目がすべて取得でき、期待結果と復元が成立したケースです。`FAIL` は取得した実測値と期待値の不一致、`BLOCKED` は前提不足・時間切れ・必須の観測不足・検証のみの実行、`ERROR` はビルド・コンパイル・実行基盤・復元のエラーです。

`backgroundActionProof` はネイティブアクション、フレーム進行、Unityフォーカスを項目別に記録します。`unityFocusTransitionVerified` は、実際のフォーカス獲得状態と喪失を両方観測した場合に `true` になります。メニュー・ボタンの通常操作は `-VisualAcceptance` の結果として分けます。

再監査・再検証の結果は、元の結果と別の証跡へ保存します。

資産制作の検査は[asset-authoring](../asset-authoring/README.md)に従います。

終了・例外・タイムアウト後は、導入済みmodと設定を元のバイト列、更新時刻、属性へ戻します。Unityの表示用レジストリ値も型と値を退避・復元します。UMMの既存DLLキャッシュと付随するPDBは保持し、この実行で作られたものは配置元のハッシュと照合して撤去します。セーブ原本もハッシュ、更新時刻、属性を照合します。復元時にゲームが起動している場合は処理を止め、証跡と配置トランザクションを残します。

復元を確認すると `Backup/` を自動解放し、`BackupRelease.json` に件数・容量・完了状態を保存します。結果、ログ、画像、入力の複製は保持します。

同じ製品ビルドのケースは保存済みの `$build` を再利用します。配置・復元では期待SHA-256と既存ファイルが一致するときだけコピーを省き、バックアップと最終照合は全対象に実施します。`Operations.json` の工程時刻で、事前検証・バックアップ・起動から検証完了・復元の所要時間を確認できます。

PowerShell 自体の強制終了などで復元が残った場合は、ゲームを終了して次を実行します。

```powershell
& .\tools\game-test\Restore-GameTest.ps1 `
    -RunDirectory '<実行証跡>' -AuthorizedGameDirectory $game
```

復元は再実行できます。インストール先の `Mods/.UBGameTestTransaction.json` が残っている間、新しい配置を拒否します。検証元のビルドと結果は、ゲームへ復元した版とそれぞれのハッシュで区別できます。

移動した証跡の元のJSONは変更しません。`tools/game-test/artifacts/Migration.json` の `mappings` に `originalRoot` と `currentRoot` を記録すると、復元時の旧 `RunDirectory`、所有マーカー、ケースとビルドの入力パスを現在の配置へ解決します。移行先は `tools/game-test/artifacts/` 配下に限定し、更新時刻はUTC ticksで照合します。

## 表示証跡のレビュー

`Invoke-GameTest`は復元後、`PresentationEvidence*.json`に記録された画像・判定・期待値・実測値・出典を`PresentationReview/Review.html`と`Summary.json`へ集約します。判定基準は各検証adapterが所有します。参照画像や出典の欠落は`NOT_RECORDED`、画像・出典の記録ハッシュとの不一致は`FAIL`として検出し、元の宣言判定も保持します。native検証が`PASS`でも、表示証跡の`FAIL`は総合`FAIL`、欠落は`BLOCKED`へ反映します。native検証の結果は`Result.json`の`nativeVerificationStatus`に保持します。

既存証跡には `& .\tools\game-test\Review-PresentationEvidence.ps1 -EvidencePath '<Runtime>' -OutputDirectory '<review>'` を使います。manifestファイルも直接指定できます。`-ReferenceImagePath '<画像>'`で参照画像を並べ、判定と画像を照合します。

## 証跡の容量管理

修正の確認・比較に必要なログ、画像、入力は保持します。不要になった復元済みバックアップは `Clear-GameTestArtifacts.ps1` で整理します。既定は削除を行わないプレビューで、対象と容量を保存先の `Storage-Cleanup-*.json` に記録します。内容を確認してから `-Apply` を付けます。

```powershell
$evidence = '.\tools\game-test\artifacts'
& .\tools\game-test\Clear-GameTestArtifacts.ps1 -ArtifactRoot $evidence
& .\tools\game-test\Clear-GameTestArtifacts.ps1 -ArtifactRoot $evidence -Apply
```

`-PruneSuperseded` を追加すると、保存先の子孫にある古い実行フォルダと検証ビルドも対象にします。保存先を分けた場合も、ケースごとと検証ビルドで、それぞれ完了日時が新しい2件を保持します。保持件数は `-KeepLatestPerCase` で変更でき、0で件数による保持を行いません。実行フォルダ内の入力・実行証跡・契約テスト用データは独立した実行として扱いません。

`-MaxAgeDays`で保持期限、`-MaxRetainedBytes`で容量上限を指定できます。0は制限なしです。期限・容量を指定すると、最新件数で保持した実行も整理対象になります。容量は復元済みの実行・検証ビルド・所有する検証用データを集計し、参照先などを保持した結果、上限を満たせない場合は`policy.budgetSatisfied=false`を記録します。

整理レポートと対応するjournalは、今回を含む最新3件を保持します。件数は`-KeepCleanupReports`で変更でき、`-PruneReports`ではレポートだけを整理します。参照されているもの、書込中・未完了・形式不明の記録は保持します。

`artifacts/`直下のログと、実行先の絶対パスだけを記録した一時テキストは、最終更新から1日後に整理します。`Migration.json`は全移行先が存在しなくなった場合に整理します。参照中・書込中のファイルと、実行フォルダ内の証跡は保持します。`-PruneLooseFiles`ではこの直下の整理とレポート整理を実行します。新しいログは、対応する実行・ビルドの保存先へ出力してください。

完了した契約テストと、復元確認済みの`ToolsAudit.json`だけが残る旧監査フォルダも対象です。空のフォルダは、1日または`-MaxAgeDays`の長い方を経過したものを整理します。参照先と`-PreserveDirectory`の指定は、これらにも適用されます。

制作処理などが参照する入力は、`-ReferencePath '<参照JSON>'`で保持します。JSONは`{"schemaVersion":1,"paths":["<保持する証跡のパス>"]}`の形式で、`paths`に`tools/game-test/artifacts/`内のファイル・フォルダを指定します。相対パスは参照JSONの場所を基準にします。

作業をまたいで保持する入力は `artifacts/StorageReferences.json` へ同じ形式で登録します。各整理処理はこのファイルを自動で読み込みます。採用候補の変更時に参照先を更新し、現在必要な原本・制作入力・比較結果を登録します。

保持する実行に `Build.json` が保存されている場合は、その原本と一致する検証ビルドも保持します。`-ValidateOnly`で完了したGameTest・Runtimeの入力検証も整理対象です。整理結果の `retainedDirectories` に、最新の実行・参照先・ビルド入力などの保持理由を記録します。

実行状態の記録がない入力検証は、実行元スクリプトと記録されたSHA-256が一致し、入力・イベント・非実行を確認できる場合に監査できます。`InputValidationAudit.json`へ証明を保存してから、通常の整理を実行します。

```powershell
& .\tools\game-test\Clear-GameTestArtifacts.ps1 -ArtifactRoot $evidence `
  -AuditInputValidation -InputProducerPath '<元の実行スクリプト.ps1>'
# 候補を確認し、同じ引数へ -Apply を追加します。
```

終了・復元を確認できた個別Runtime実行も対象です。結果と入力ハッシュを整理レポートへ保存し、所有する検証用データと実行証跡を先に撤去してから、参照されなくなったビルドを整理します。

`Invoke-GameTest.ps1`はゲームの停止と復元を確認できた実行の`artifacts/.native/`を整理し、`NativeUserDataRelease.json`に記録します。新規・変更されたユーザーコンテンツ、セーブ、キャラクターの出力は保持します。保存が必要な実行は`-KeepNativeUserData`、制作入力として再利用するパスは`-StorageReferencePath '<参照JSON>'`で指定します。

復元が完了した検証の終了後に、`-EvidenceRoot`で指定した保存先の古い実行をケースごとに最新2件・合計40 GBを目安に整理します。容量の判定では、同じファイルへのハードリンクを一つに数え、圧縮後の保存量を使います。今回の実行、使用したビルド、保持対象の入力を残し、上限の超過は`Result.json`と整理レポートに記録します。容量は`-MaxRetainedEvidenceBytes`で変更でき、0で自動整理を無効にします。作業領域全体は [Clear-ToolStorage.ps1](../README.md#生成物と追跡範囲) で整理します。

必須検証コマンドは、検証で増えた証跡を整理します。資源の制作記録や保持条件が変わったときは、[作業領域全体の整理](../README.md#生成物と追跡範囲)を実行します。正式ビルドと実ゲーム検証の成功記録は整理と独立して保存します。検証証跡の容量上限を適用するときも、最後に適用した作業領域全体の整理記録を保持します。

`New-GameTestBuild.ps1`は最新2件の検証ビルドにモデル資源を保持し、それ以前の同じ保存先のビルドではモデル資源を解放します。DLL・ビルドの記録・検証結果は保持し、解放内容を`BuildAssetRelease.json`へ記録します。古いビルドの再実行に使う資源は、`-StorageReferencePath '<参照JSON>'`で保持します。今回のビルド時に解放を行わない場合は`-KeepStagedAssets`を指定します。

既存の検証用データを個別に整理するには、`Clear-GameTestArtifacts.ps1 -ArtifactRoot $evidence -ReleaseNativeUserData -ReferencePath '<参照JSON>'`で候補を確認し、`-Apply`を付けます。

比較用などの証跡は `-PreserveDirectory` に配列で指定します。指定したフォルダとその配下はバックアップも含めて保持します。`tools/game-test/Cases/`・`tools/game-test/Scenarios/` から名前を参照される実行フォルダ、復元未完了の実行、未解決の配置マーカーがあるゲームの証跡、未知のバックアップファイルも保持します。対象は `tools/game-test/artifacts/` 配下に限り、reparse pointを含むツリーの整理は拒否します。

モデル制作の旧catalogは、[モデル制作の整理](../blender-models/CharacterFaces/README.md#旧catalogの整理)で作った一覧を `-GeneratedPayloadPlanPath '<PayloadRetirementPlan.json>' -ReferencePath '<保持する入力のJSON>'` に渡して整理します。実行・ビルドの整理とは別に実行し、一覧の全ファイルについてSHA256・容量・更新時刻と保持対象を照合します。生成元の記録も削除中は読取専用で保持し、生成の再開や採用版の変更と競合しないようにします。ソース、manifest、レシピ、ログは保持します。

## Gitの追跡範囲

実行スクリプト、共通実装、`Probes/SaveSmokeProbe.cs`、`Probes/CharacterModelRecoveryProbe.cs`、環境自身の契約テストとREADMEを追跡します。`Scenarios/`のコード・期待値・テスト用データ、`Cases/`のセーブ・固定設定、`artifacts/`のログ・画像・レポート、一時ファイルは追跡しません。依存する実行基盤は[Runtime verification](../runtime-verification/README.md#gitの追跡範囲)に従います。
