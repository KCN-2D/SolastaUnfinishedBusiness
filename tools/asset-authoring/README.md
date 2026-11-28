# モデル・骨格アニメーション制作ツール

BlenderのPython APIで生成、書き出し、再読み込み検証、PNGプレビュー出力を実行し、必要な資産をUnity形式へ変換します。パス表記は[ツール共通の規約](../README.md#パス表記)に従います。

Pythonツール用の環境はPython **3.14.10**で作成します。リポジトリのルートで実行してください。

```powershell
$pythonRoot = 'tools\asset-authoring\workspace\Tools\Python-3.14.10'
$pythonArchive = 'tools\asset-authoring\workspace\Tools\python-3.14.10.zip'
New-Item -ItemType Directory -Path (Split-Path $pythonArchive) -Force | Out-Null
try {
    Invoke-WebRequest 'https://api.nuget.org/v3-flatcontainer/python/3.14.10/python.3.14.10.nupkg' -OutFile $pythonArchive
    Expand-Archive -LiteralPath $pythonArchive -DestinationPath $pythonRoot
} finally {
    if (Test-Path -LiteralPath $pythonArchive) { Remove-Item -LiteralPath $pythonArchive -Force }
}
& "$pythonRoot\tools\python.exe" -m venv tools\asset-authoring\workspace\Python
& tools\asset-authoring\workspace\Python\Scripts\python.exe -m pip install --no-cache-dir -r tools\asset-authoring\requirements.txt -r tools\localization\requirements.txt
```

## Python処理の計測

共通Python環境の`py-spy`で、実行中のPython処理を計測します。対象のプロセスIDと、`tools/game-test/artifacts`以下の出力先を指定します。同じコマンドの親子プロセスがある場合は、実処理を行う子プロセスを選びます。計測の終了後に表示される`Samples`と`Errors`を確認します。

```text
tools\asset-authoring\workspace\Python\Scripts\py-spy.exe record --pid <PID> --duration 15 --rate 50 --format speedscope --output <作業先\profile.json>
```

## アイコン制作

リポジトリのルートで実行します。[画像・アイコンの作成ルール](../../.codex/PROJECT_GUIDE.md#画像アイコンの作成と差し替え)に沿って参照画像と表示先を確認し、次の手順で制作します。

1. sprite参照を一覧化します。

```powershell
& tools\asset-authoring\workspace\Python\Scripts\python.exe tools\asset-authoring\icon_pipeline.py catalog --output tools\game-test\artifacts\IconWork\SpriteSources.json
```

`SpriteSources.json`から使用する行を選び、`references`配列を持つ`NativeReferences.json`へ保存します。MOD定義を使う場合は`--blueprint-root Diagnostics\UnfinishedBusinessBlueprints`を指定します。

2. 実ゲームから参照画像を抽出します。

```powershell
& tools\asset-authoring\workspace\Python\Scripts\python.exe tools\asset-authoring\icon_pipeline.py capture-source --spec tools\game-test\artifacts\IconWork\NativeReferences.json --output tools\game-test\artifacts\IconWork\NativeIconReferences.cs
```

生成されたC#を[個別プローブ](../runtime-verification/README.md)の`-ProbeSource`、`NativeIconReferences`を`-ProbeType`として実行します。出力は`NativeIconReferences.json`と参照画像です。

3. 制作条件を`Contract.json`へ記述します。

```json
{
  "subject": "効果や行動",
  "composition": "本体の向き、配置、尺度、差分記号",
  "artDirection": "参照画像に合わせる色、輪郭、陰影、余白",
  "outputSize": [128, 128],
  "transparentBackground": true,
  "references": [
    {
      "definitionType": "ActionDefinition",
      "definition": "StunningStrikeToggle",
      "spritePath": ["guiPresentation", "spriteReference"]
    }
  ],
  "usages": [
    {
      "id": "action-toggle",
      "role": "能力の使用を切り替えるトグル",
      "screen": "CharacterActionPanel",
      "binding": "CharacterActionItem.Bind → CharacterActionItemForm",
      "size": [32, 32],
      "preserveAspect": true,
      "evidence": ["NativeIconUsages.json", "NativeToggle.png"],
      "states": [
        {"name": "off", "tint": [160, 160, 160, 255], "background": [24, 24, 24, 255]},
        {"name": "on", "tint": [255, 224, 160, 255], "background": [24, 24, 24, 255]}
      ]
    }
  ]
}
```

`outputSize`と`size`は横幅・高さです。`tint`と`background`はRGBAの0～255で、表示先の着色と親の透明度を反映します。`spritePath`はプロパティ名と配列添字、`evidence`は表示経路を確認したファイルのパスです。相対パスは`Contract.json`から解決します。

表示部品の値は、対象画面を開いてスクリーンショットを保存した後、`NativeIconReferences.Observe(image, usage, state, screenshotPath)`で記録できます。出力の`NativeIconUsages.json`には最終sprite、寸法、着色、縦横比保持、Canvas倍率が含まれます。

4. 制作条件を固定し、`Brief.json`の`imageGeneration`と`references`の画像を生成へ渡します。

```powershell
& tools\asset-authoring\workspace\Python\Scripts\python.exe tools\asset-authoring\icon_pipeline.py prepare --references <抽出結果のNativeIconReferences.json> --contract tools\game-test\artifacts\IconWork\Contract.json --output tools\game-test\artifacts\IconWork\Brief.json
```

5. 候補と比較画像を作成します。

```powershell
& tools\asset-authoring\workspace\Python\Scripts\python.exe tools\asset-authoring\icon_pipeline.py finish --brief tools\game-test\artifacts\IconWork\Brief.json --source <生成画像.png> --output <採用候補.png> --review tools\game-test\artifacts\IconWork\Review.png
```

比較画像は、指定した表示サイズ・背景・着色で候補と参照を並べます。採用画像を定義へ設定し、正式ビルド後に対象画面で確認します。参照画像、制作条件、比較結果は同じ作業フォルダーに保存されます。

## 3D制作の必要条件

- Windows、PowerShell
- Blender **4.5.9 LTS**。既定の配置先は`tools/asset-authoring/workspace/Tools/blender-4.5.9-windows-x64/blender.exe`
- Unity資産をビルドする場合はUnity Editor **2019.4.37f1**、Windows 64bit用ビルド機能

別の配置先は`-BlenderPath`または`-UnityPath`で指定します。Blender APIを使う処理はBlender同梱Pythonで実行します。

## 実行

リポジトリのルートから実行します。

```powershell
.\tools\asset-authoring\Invoke-AssetAuthoring.ps1
```

既定では静的モデルと1秒の骨格アニメーションを生成し、OBJ / FBXを別プロセスで再読み込みして検証します。

| 引数 | 用途 |
| --- | --- |
| `-SourcePath` | 追加で読み込むスクリプト・設定ファイル。原本とハッシュを保存し、各工程の前後に変更を検出 |
| `-DependencyPath` | 出力が参照する入力・既存成果物。整理時の保持対象 |
| `-PipelinePath` | 実行するPythonスクリプト。既定は`tools/asset-authoring/blender_pipeline.py` |
| `-QualityProfilePath` | モデル側の検証要件JSON。指定時は最後に共通の`validate-quality`工程を実行 |
| `-Stages` | 順番に実行する工程。既定は`generate`、`verify-static`、`verify-rig` |
| `-ResultName` | 最新の成功結果を`last-<名前>-success.json`に保存。省略時は`last-success.json` |
| `-BlenderPath` | Blender実行ファイル |
| `-Threads` | CPUスレッド数。既定2、範囲1～64 |
| `-CyclesBackend` | 明示して使うCycles GPUバックエンド。`CUDA`、`OPTIX`、`HIP`、`METAL`、`ONEAPI` |
| `-CyclesDeviceId` | 対象バックエンドから実際に列挙したデバイスID。`-CyclesBackend`と同時に指定 |
| `-OutputRoot` | 出力の親フォルダ。`tools/asset-authoring/workspace/`配下を指定 |

GPUを指定すると、そのBlenderプロセスで対象デバイスを使用し、各工程の選択結果を`reports/<工程名>-cycles-device.json`へ保存します。指定したデバイスが利用できない場合は停止します。省略時は各制作処理の描画設定を使います。

個別モデルの生成処理はモデル側に置き、`-PipelinePath`と`-Stages`を指定して実行します。各工程は`--stage <工程名> --output <出力先>`を受け取り、`reports/<工程名>.json`へ`stage`と`status`を出力します。成功時の`status`は`passed`です。

PowerShellの実行ポリシーで停止した場合は、次の形式で起動します。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\asset-authoring\Invoke-AssetAuthoring.ps1
```

## モデルごとの検証要件

生成スクリプトと同じモデル側のフォルダに検証要件JSONを置き、`-QualityProfilePath`で指定します。`required_stages`の工程を順番どおり実行し、書き出したOBJの寸法・材質名・三角形数と、指定した全プレビューを別プロセスで検査します。

```json
{
  "schema_version": 1,
  "required_stages": ["generate", "verify"],
  "obj_assets": [{
    "path": "static/Model/Model.obj",
    "bounds_metres_y_up": {"min": [-0.1, 0, -0.1], "max": [0.1, 0.3, 0.1], "tolerance_metres": 0.0002},
    "materials": ["Main"], "max_triangles": 1000
  }],
  "previews": [{
    "path": "previews/model_front.png", "view": "front", "width": 384, "height": 384,
    "engine": "BLENDER_WORKBENCH", "camera_direction": [0, -1, 0]
  }]
}
```

寸法はOBJのY上座標、カメラ方向はBlender上で被写体からカメラへ向かう方向です。カメラの許容角度は既定0.5度で、プレビューごとに`angle_tolerance_degrees`を指定できます。`obj_assets`と`previews`は、必要な検証をそれぞれ列挙します。

共通の`render_preview`と`render_views`はPNGに対応する`.capture.json`へ実際のカメラ・描画エンジン・画像ハッシュを保存します。独自の描画処理を使う場合は、描画直後に共通関数`preview_receipt(path, view="front")`を呼びます。

```powershell
.\tools\asset-authoring\Invoke-AssetAuthoring.ps1 `
    -PipelinePath .\tools\blender-models\Model\generate.py -Stages generate,verify `
    -QualityProfilePath .\tools\blender-models\Model\quality.json
```

## 出力と検証

出力先は既定で`tools/asset-authoring/workspace/Output/<日時>-<識別子>/`です。以下の出力ファイル・フォルダと、工程が出力する`reports/<工程名>.json`は、この実行フォルダが基準です。終了コード0と`run.json`の`status=passed`で全工程の成功を確認します。

`validation_scope=blender_quality_profile`では要件JSONの全項目、`declared_pipeline_stages`では指定した工程の結果を確認しています。要件JSONを指定した場合は`quality.status=passed`も確認します。

```powershell
$result = Get-Content .\tools\asset-authoring\workspace\Output\last-success.json -Raw | ConvertFrom-Json
Invoke-Item $result.output
```

| 出力 | 内容 |
| --- | --- |
| `sources/` | 編集用の`.blend` |
| `static/` / `rig/` | 既定サンプルのOBJ / MTL、骨格付きFBX |
| `previews/` | 再読み込み後の正面・側面・上面・斜視、アニメーション代表フレーム、比較画像、描画情報 |
| `reports/` | 工程別の検査結果と測定値 |
| `InputSources/` | 実行したスクリプトの原本 |
| `failures/` | 検査失敗時のBlenderシーン |
| `run.json` | 入力・出力のハッシュ、工程の時間、測定値、成否 |

共通検証処理は`tools/asset-authoring/blender_pipeline.py`にあります。保存した`.blend`を開き直し、OBJ / FBXの座標、bounds、三角形の接続・向き、面の材質割当・基本色、面頂点のUV・法線を照合します。骨格サンプルは3本の骨、頂点ごとのウェイト、25フレーム全ての変形行列とスキンを比較します。書き出し時の三角形分割を揃えるため、サンプルの原本にはTriangulate modifierを設定しています。

| 比較項目 | 許容誤差 |
| --- | --- |
| 座標・bounds | 0.0002 m |
| UV | 0.00001 |
| 単位法線の距離 | 0.0001 |
| 材質の基本色RGBA | 0.00001 |
| ウェイト | 0.00001 |
| 骨の変形行列要素 | 0.0002 |

工程のログは`reports/<工程名>.log`に保存します。失敗した実行も入力、書き出し資産、測定値、シーンを保持し、最新成功結果の参照は更新しません。

共通検証の契約テストは次のコマンドで実行します。

```powershell
.\tools\asset-authoring\Invoke-AssetAuthoring.ps1 `
    -PipelinePath .\tools\asset-authoring\tests\quality_contracts.py -Stages verify-contract -ResultName quality-contracts
```

UV境界、髪、手足の数値検証だけを実行する場合は、`-Stages verify-surfaces`を指定します。

採用するOBJ / MTL / テクスチャを`SolastaUnfinishedBusiness/BlenderModels/`へ反映した後、[正式ビルド](../CustomBuildLocal/README.md)でパッケージを作ります。

## UBのOBJ形式

- `SolastaUnfinishedBusiness/BlenderModels/<Name>/<Name>.obj`と同じフォルダに、同名の`<Name>.mtl`を配置します。
- 面は三角形、インデックスは正の1始まりの`v/vt/vn`にします。法線は必須です。
- OBJはY上、+Z前です。1数値を1 Unity local unitとして扱います。
- モデル名・材質名・テクスチャの相対パスに空白を含めません。
- MTLの`map_Kd`は色、`map_Bump`は法線画像として読み込まれます。
- 独自shaderが必要な場合は、互換Unityで作成した`<Name>.materials.bundle`をOBJと同じフォルダへ配置します。MTLと同名のMaterialを複製し、MTLの色・透明度・テクスチャ等を反映します。shaderの描画パス・ブレンド設定はMaterial側で指定します。
- 三角形ごとに3頂点へ展開されるため、展開後の頂点数を65,536未満にします。

読み込み処理は`SolastaUnfinishedBusiness/CustomUI/CustomModels.cs`にあります。

## キャラクターメッシュの制作

Solastaの原本をBlenderへ読み込み、顔・髪・髭の全LODを造形します。結果を`.blend`で保存し、Blenderで評価したメッシュをrenderer座標へ書き出します。

```powershell
& <Blender.exe> --background <制作シーン.blend> --python-exit-code 1 `
  --python .\tools\asset-authoring\export_character_meshes.py -- `
  --request <出力対象.json> --output <Blender出力先>
```

出力対象JSONには`schemaVersion`の`1`、配布資源の`bundle`名、`meshes`を指定します。各行はBlenderの`object`名、Unityの`name`、元rendererのMeshの`pathId`、ワールドからUnity renderer座標への4行4列の`worldToUnity`を持ちます。顔は`firstVertex=0`と`retainedTopology=true`を指定します。

同じ制作シーンの資源は`--request`にJSONまたはその配置先を指定できます。元の座標を保持する布や接触部には、頂点属性`retained_vertex`と`retained_position`を使います。`retained_position`は元のUnity renderer座標です。

`character_mesh_authoring.py --source <元の組み立て済み資源> --output <制作先> --blender-export <エクスポート先>`でUnity入力を作ります。個別の`BlenderExport.json`も指定できます。`BuildPlan.json`の`meshRecipe.path`を`Invoke-UnityAssetBuild.ps1 -MeshRecipePath`へ渡します。分割してビルドした場合は各`unity-report.json`を`--unity-report`にまとめて指定します。`ResourceAssembly.json`に制作シーン、各LOD、Unityの再読み込み結果を記録します。

組み立て済みの髪・髭を元のトポロジーで調整する場合は、書き出し指定の各LODに`retainedGroom: true`を設定します。

組み込み時の`--workers`で同時に処理する資源数を指定できます。同じ入力で再実行すると、保存内容を照合して完了済みの資源を再利用します。

髪・髭はバニラのメッシュ全体を`firstVertex=0`で書き出します。`nativeGroom`に元bundleの`path`と`sha256`、メッシュの`pathId`、rendererの`rendererPathId`を指定します。rendererが別bundleにある場合は`rendererBundle`でそのパスとSHA256も指定します。

組み込み済みの髪・髭で元の材質を共有するLODは、`--source <組み込み済み資源> --output <新しい候補> --repair-native-groom-lods`で材質と髪色の適用先を揃えます。

ゲーム内で選べる顔は、該当する種族・出自で選んで確認します。NPCは元のプレゼンテーションで描画します。選択肢にもNPCにも対応しない顔資源は、そのプレハブ自身の骨格で確認します。

## 骨格付きFBXのUnity資産への変換

UBのOBJ経路は静的メッシュ用です。骨格付きFBXは、`tools/asset-authoring/UnityAssetBuild/`のテンプレートからPrefab、AnimatorController、AssetBundleを作成します。

```powershell
$result = Get-Content .\tools\asset-authoring\workspace\Output\last-success.json -Raw | ConvertFrom-Json
.\tools\asset-authoring\Invoke-UnityAssetBuild.ps1 `
    -UnityPath 'C:\Tools\Unity\2019.4.37f1\Editor\Unity.exe' `
    -FbxPath (Join-Path $result.output 'rig\UBSampleRig.fbx')
```

作業先は`tools/asset-authoring/workspace/UnityWorkspace/<日時>-<識別子>/Project/`です。実行フォルダ直下の`Editor.log`と、`Project/BuildOutput/unity-report.json`でビルド・再読み込み結果を確認します。

`-ColorSpace`で出力先の色空間を`Linear`または`Gamma`に指定します。既定は`Linear`です。

`-ValidateOnly`を付けると、入力の宣言と参照ファイルの検査だけを実行します。共通の入力検査は`tests/Test-UnityAssetBuildContracts.ps1 -InputValidationOnly`で確認できます。

認証済みEditorを使う場合は、作業用Projectに`-GuiProjectPath`を指定します。`-StartBackgroundEditor`を付けると、Unity CLIから非入力デスクトップへEditorを起動し、ジョブ終了後にEditorとデスクトップを解放します。PowerShell 7とUnity CLIが必要です。

```powershell
pwsh -NoProfile -File .\tools\asset-authoring\Invoke-UnityAssetBuild.ps1 `
    -UnityPath 'C:\Tools\Unity\2019.4.37f1\Editor\Unity.exe' `
    -FbxPath (Join-Path $result.output 'rig\UBSampleRig.fbx') `
    -GuiProjectPath '<作業用Projectのパス>' -InstallGuiWorker -StartBackgroundEditor
```

Unity CLIは既定で`%LOCALAPPDATA%\Unity\bin\unity.exe`を使います。別の配置先は`-UnityCliPath`で指定します。既に開いているEditorを使う場合は`-StartBackgroundEditor`を外します。初回とworker更新時は`-InstallGuiWorker`で本体とコンパイル用の識別子定義を配置し、既存Editorでは`Assets > Refresh`で読み込みます。

workerの結果にはAssemblyへ埋め込んだソース識別子を記録し、呼び出し側で依頼時の期待値と照合します。起動の受付、各パックの結果とも、識別子の欠落・不一致は失敗にします。独自workerにも同じ照合を設けます。

指定したUnity Projectを基準に、FBXと生成アセットは`Assets/AuthoringJobs/<ジョブ名>/`、ジョブ・結果・AssetBundleは`.asset-authoring-jobs/<ジョブ名>/`へ保存します。Editorのメインスレッドでインポート、ビルド、再読み込みを行い、開いているシーンは変更しません。非占有起動のPID・開始時刻・デスクトップ・入力状態・正常終了は`.asset-authoring-jobs/BackgroundSessions/<識別子>/session.json`へ記録します。既存Editorを使った場合は終了せず、起動したEditorだけを終了します。失敗したジョブも保持します。

非占有起動の契約テストでは、既存workerの継続、2回の制作・再読み込み、入力不正時の後始末を検証します。

```powershell
pwsh -NoProfile -File .\tools\asset-authoring\tests\Test-UnityAssetBuildContracts.ps1 `
    -UnityPath 'C:\Tools\Unity\2019.4.37f1\Editor\Unity.exe' `
    -GuiProjectPath '<作業用Projectのパス>' `
    -FbxPath (Join-Path $result.output 'rig\UBSampleRig.fbx') `
    -BackgroundEditorOnly -InstallGuiWorker
```

GUI経路の契約テストは、現在のworkerを読み込んだProjectを指定して実行します。

```powershell
.\tools\asset-authoring\tests\Test-UnityAssetBuildContracts.ps1 `
    -UnityPath 'C:\Tools\Unity\2019.4.37f1\Editor\Unity.exe' `
    -FbxPath (Join-Path $result.output 'rig\UBSampleRig.fbx') `
    -GuiProjectPath '<作業用Projectのパス>'
```

`-CliTimeoutOnly`は起動CLIのタイムアウト後の終了処理、`-CallerStopOnly`は起動待ちの中断・呼び出し元終了後の停止を検証します。どちらもEditorを起動せず、非入力デスクトップ上でテスト用CLIを使います。`-FbxPath`は不要です。

Pythonでレシピを生成する場合は、[asset_names.py](asset_names.py)の`ResourceName(key, label, detail, suffix)`と`resource_names`を使い、元資産名を`label`、同名を区別するメッシュ・材質名を`detail`、LODや用途を`suffix`に指定します。生成前に`assert_path_budget`で出力先の絶対パスと処理ごとの文字数上限を照合し、Unity入力は`.meta`を含む長さで確認します。

材質・シェーダーを同梱する場合は、`-FbxPath`の代わりに`-MaterialRecipePath`を指定します。

```powershell
.\tools\asset-authoring\Invoke-UnityAssetBuild.ps1 `
    -UnityPath 'C:\Tools\Unity\2019.4.37f1\Editor\Unity.exe' `
    -MaterialRecipePath '<材質レシピ.json>' -GuiProjectPath '<作業用Projectのパス>'
```

レシピは`schemaVersion=1`、`bundleName`、`assets`、`materials`を持つJSONです。`assets`にはレシピからの相対`path`と小文字の`sha256`を記録します。入力は`.shader`、`.cginc`、`.hlsl`、`.png`、`.jpg`、`.jpeg`、`.tga`に対応します。

各材質は`name`、宣言したShaderの相対`shader`、検証する`requiredPasses`を指定します。`renderQueue`と`properties`は任意です。プロパティは`name`と`kind`に加え、`float`なら`value`、`color`なら4成分の`rgba`、`texture`なら宣言した入力の相対`texture`を指定します。ビルド後はMaterial、Shader、必要な描画パス、設定値を再読み込みで照合します。レシピとShaderは各モデルの制作ファイルと一緒に管理します。

契約テストにも`-MaterialRecipePath`を渡すと、材質の再読み込み、描画パス不足、プロパティ型の不一致、入力ハッシュ不一致を確認します。同名のShaderや同名・同寸法のTextureについても、宣言した資産パスに対応するbundle内参照と照合します。

材質だけを再検証する場合は、契約テストに`-MaterialsOnly -MaterialRecipePath '<材質レシピ.json>'`を指定し、`-FbxPath`を省略します。workerを更新する場合は`-InstallGuiWorker`を追加します。

頂点チャンネルを保ったMesh AssetBundleを作成するには、`-MeshRecipePath`を指定します。

```powershell
pwsh -NoProfile -File .\tools\asset-authoring\Invoke-UnityAssetBuild.ps1 `
    -UnityPath 'C:\Tools\Unity\2019.4.37f1\Editor\Unity.exe' `
    -MeshRecipePath '<メッシュレシピ.json>' -GuiProjectPath '<作業用Projectのパス>' `
    -InstallGuiWorker -StartBackgroundEditor
```

レシピは`schemaVersion=1`、`bundleName`、`meshes`を持ちます。各meshは一意な`name`、`vertices`、`normals`、`tangents`、`uvChannels`、`subMeshes`、`bounds`、`indexFormat`を指定します。`colors`は任意のRGBA配列です。頂点・法線は3成分、接線・色は4成分の平坦な数値配列で、使わない法線・接線は空配列にします。UVは`channel`（0〜7）、`dimension`（2・3・4）、`values`を指定します。submeshは`topology=Triangles`と`indices`、boundsは3成分ずつの`center`と`size`、indexFormatは`UInt16`または`UInt32`です。

複数のレシピをまとめてビルドする場合は、`-MeshRecipePath`へ2〜16件の配列を渡します。通常は8件程度に分けて実行します。レシピごとの`bundleName`は一意にし、各入力と相対パスの参照先を別々に保存します。

```powershell
$recipes = @('<モデルAのレシピ.json>', '<モデルBのレシピ.json>')
.\tools\asset-authoring\Invoke-UnityAssetBuild.ps1 `
    -UnityPath 'C:\Tools\Unity\2019.4.37f1\Editor\Unity.exe' `
    -MeshRecipePath $recipes -GuiProjectPath '<作業用Projectのパス>'
```

Unityのビルド呼び出しをまとめ、配布用bundleはレシピごとに出力します。作成・保存・再読み込みの全チャンネル検査も各bundleで行い、`unity-report.json`の`bundles`へ結果を記録します。1件だけを指定した場合の入力形式と出力は従来どおりです。

大きいメッシュは、数値データを別ファイルへ出力できます。同じディレクトリに新しいレシピ名を指定すると、Textureの相対パスを引き継げます。

```powershell
python .\tools\asset-authoring\UnityAssetBuild\mesh_recipe_codec.py `
    --input '<ディレクトリ>/mesh-recipe.json' --output '<ディレクトリ>/mesh-binary.json'
```

出力レシピは`meshes`の代わりに`numericPayload`の形式名・相対パス・SHA256・byteLengthを持ちます。JSONと数値ファイルはそれぞれ64MiB以下です。数値ファイルはlittle-endianのbinary32/int32とUTF8名を使い、頂点・骨格・表情の物理順序とビット列を保持します。

surface bindingは、元の識別・行列・頂点対応をbinary32とgzipで保存できます。
`schemaVersion=1`は単一anchorの`UBSFB001`形式です。複数の元頂点から補間した非clothの追加頂点は`schemaVersion=2`の`UBSFB002`形式を使い、各頂点の`sources`に元頂点の`anchor`と正の`weight`（合計1）を指定します。元の頂点列は先頭へ順番どおりに保持し、その`sources`は各元頂点自身と重み1にします。
生成した表面の元三角形を保持する場合は、`schemaVersion=3`の`UBSFB003`形式を使います。`sourceVertexCount`に元頂点数を指定し、追加頂点の`surface`へ元スロット内の`triangle`（元頂点index 3個）と`barycentric`（非負、合計1）を保存します。元頂点と`native=true`の頂点の`surface`は`null`にします。

UVの継ぎ目を跨ぐ曲面には`schemaVersion=4`の`UBSFB004`形式を使います。`surface`にテクスチャの出所を保持し、`geometrySurface`に変形を駆動する元三角形と補間座標を指定します。位置、骨の重み、全変形フレームの位置が一致する頂点同士で駆動面を共有し、法線だけが異なるUVの継ぎ目でも曲面を接続します。既存の付着方式を使う頂点の`geometrySurface`は`null`にします。

```powershell
python .\tools\asset-authoring\UnityAssetBuild\mesh_recipe_codec.py --surface-binding `
    --input '<binding.json>' --output '<model.binding.bytes>'
```

骨格データは任意の`skin`に、`bindPoses`（骨ごとにUnityの`Matrix4x4[i]`順、列優先の16成分）、`boneWeights`（頂点ごとに降順の4成分、合計1）、`boneIndices`（頂点ごとに4成分、bindPoses内の骨番号）を指定します。`blendShapes`は物理index順の配列で、各要素に`name`と`frames`を指定します。同名のチャンネルも分離して保持し、名前で検索した際の最初のindexを照合します。各frameは昇順の`weight`と、頂点ごとに3成分の変位配列`vertices`・`normals`・`tangents`を持ちます。

同じbundleへTexture2Dを含める場合は、レシピ直下に任意の`textures`配列を指定します。各要素は`name`、レシピからの相対`path`、小文字の`sha256`、真偽値の`normalMap`・`sRGB`・`mipmaps`を持ちます。PNG / JPG / JPEG / TGAに対応し、`name`は拡張子を除いたファイル名と一致させます。名前とパスは一意にします。たとえば法線画像は`{"name":"SurfaceNormal","path":"Textures/SurfaceNormal.png","sha256":"<64桁のハッシュ>","normalMap":true,"sRGB":false,"mipmaps":true}`と宣言します。

`normalMap=true`の画像は、接線空間のX・Y・ZをRGBの0〜1へ格納します。RGBA8の法線は共通関数`normal_map_rgb(rgba, source_encoding)`で変換でき、`source_encoding`に`RGB`・`RG`・`AG`を指定します。

テクスチャのみのbundleは`meshes=[]`と1件以上の`textures`で作成します。

既存bundleのMesh・Texture2Dを再梱包するには、同じレシピの`sourceBundles`に相対`path`、`sha256`、`assets`を指定します。各assetの`asset`は元bundle内の完全パス、`type`は`Mesh`または`Texture2D`、`name`は出力名です。`meshes`・`textures`との併用もできます。選んだassetを複製して保存し、全数値チャンネルのビット列、表情チャンネルの物理順序・範囲、テクスチャの圧縮形式・全mipを保存後と再梱包後に照合します。出力名以外のデータは保持し、未選択のassetは収録しません。元bundleのハッシュと、全出力名・入力パスの重複も検査します。

```json
{"schemaVersion":1,"bundleName":"model.bundle","meshes":[],"sourceBundles":[{"path":"Source/Model.bundle","sha256":"<64桁のハッシュ>","assets":[{"asset":"assets/generated/original.asset","type":"Mesh","name":"Model"}]}]}
```

Texture2Dの圧縮ブロックを部分的に置き換える場合は、そのassetに任意の`encodedTexturePatch`を指定します。形式の組み合わせは`DXT5Crunched`→`DXT5`、`DXT5`→`DXT5`、`DXT1`→`DXT1`です。`width`・`height`・`mipCount`と、元バイト列の`sourceRawSha256`を宣言します。`sourceMipPayload`と`patchedMipPayload`は、全mipを順に連結したBC3またはBC1データの相対`path`（`.bin`）、`sha256`、`byteLength`です。元形式が`DXT5`または`DXT1`の場合は`sourceRawSha256`と`sourceMipPayload.sha256`を一致させます。各ファイルは64MiB以下とします。

`mips`には全段を順番に列挙し、各段の`level`・`offset`・`byteLength`・`sourceSha256`・`patchedSha256`・`allowedBlocks`を指定します。1ブロックは4×4画素で、BC1は8バイト、BC3は16バイトです。`allowedBlocks`は段内の行優先indexを昇順・重複なしで列挙し、対象外のバイト列を元データと照合します。元Textureと展開した圧縮データは、実際のGPU画素を全mipで照合してから保存します。色空間・sampler・normal packingのmetadataも引き継ぎます。

元Textureが読取不可の場合は、任意の`sourceEncodedStorage`へ`serializedFile`、PPtrの`pathId`（文字列）、`textureName`、`streamMember`、`streamOffset`、`byteLength`、`storedImageCount=1`を指定します。`streamPayload`には、元bundle内のresS member全体を抽出した`.bin`の相対`path`、`sha256`、`byteLength`を記録します。抽出前に元bundle・asset・PPtr・同bundle内memberの対応を照合し、指定範囲のSHAを`sourceRawSha256`へ固定します。元TextureのCPU保持flagを保ち、実GPU寸法、保存側の画像数、metadata、全mipのGPU画素を照合します。この場合はreportの`sourceRawAuthority="pinned-native-stream-plus-all-mip-gpu"`へ取得根拠を記録します。

任意の`readable`はTextureのCPUデータ保持を指定し、省略時は元の値を継承します。`false`の場合は、保存したmetadata・圧縮バイト列と、再読み込みしたTextureの寸法・sampler・全mipのGPU画素を照合します。reportの`dataValidationScope`は`"saved-encoded-bits-and-reloaded-gpu"`です。

Blenderで既存の頂点法線を設定する場合は、共通関数`set_mesh_custom_normals(mesh, normals)`を使います。頂点ごとの3成分配列を渡すと、スムーズ表示を設定してから法線を適用します。

RGBAの各チャンネルに材質データを保存するPNGは、共通関数`write_packed_rgba(path, width, height, rgba)`で出力できます。`rgba`には下の行から並べたRGBA8の`bytes`を渡します。色空間の変換は呼び出し側で行い、関数は渡された値を保持して保存します。

`normalMap=true`はUnityのNormalMapとして取り込み、ハイト画像からの変換を無効にします。法線画像の`sRGB`は`false`にします。取込時は通常圧縮、宣言したmipmap設定を使い、圧縮データの照合のためRead/Writeを有効にします。任意の`crunchedCompression`は真偽値、`compressionQuality`は0〜100の整数です。省略時はCrunch無効・品質50になり、`"crunchedCompression":true,"compressionQuality":100`で高品質のCrunch圧縮を指定できます。作成時、保存したasset、bundle再読み込み後の取込設定、名称、寸法、TextureFormat・graphicsFormat、mip数、圧縮済み生データのハッシュを照合します。

非有限値、不正な配列長・indices・bounds、重複名・UV、骨番号・ウェイト・frame順の不整合を拒否します。作成直後、保存したasset、AssetBundle再読み込み後に全チャンネルのfloat32ビット列、UV次元、indices、submesh、bounds、名称、骨格・blendshape全frameを照合します。契約テストに`-MeshesOnly -MeshRecipePath '<メッシュレシピ.json>'`を渡すと、指定レシピと共通の骨格付き複数frame fixtureのビルド、不正入力の拒否を確認します。

## 作業データの整理

通常の生成では、入力依存とジョブの所有範囲を登録し、終了時に成果物のハッシュを保存します。Unityのローカル生成処理は`Register-AssetAuthoringJob`と`Complete-AssetAuthoringJob`で、ジョブの成果物、Unityへの取込用コピー、セッションを登録します。

キャラクター資源と数値メッシュの生成処理は、開始時に入力のcatalogまたは制作receiptと出力先を`.resource-work/`へ登録します。出力先を`--workspace`で指定するコマンドも同じ登録を行います。生成データは`payload`、参照を記録するreceiptは`metadata`としてSHA256とともに保存し、数値JSONやbindingも整理の対象にします。失敗・中断した生成物と、作業前から存在したファイルを区別します。[全ツールの整理](../README.md#生成物と追跡範囲)では、旧形式の制作入力・receiptから所有を確認できる候補も対象にします。

旧catalogで重複するbundleは、`catalog_archive.py --report <ResourceLifecycle.json> --output <証跡フォルダー>`で容量を確認し、`--apply`でSHA256ごとに保管できます。再制作で旧catalogを使う場合は、`--restore <旧catalogの作業先>`で元のパスを復元します。特定のbundleだけが必要な場合は`--file <bundle名>`を指定します。

保管済みbundleを開発共有に移すには、`catalog_archive.py --offload <共有内のプロジェクトフォルダー> --output <証跡フォルダー> --apply`を実行します。移動先はプロジェクトフォルダー内の `ColdStorage\CatalogObjects` です。コピーと照合を先に行う場合は`--copy-only`を指定します。移したbundleは`--restore`で復元できます。

開発共有の設定後は `--report <ResourceLifecycle.json> --offload-retired <旧catalogの作業先> --output <証跡フォルダー>` で制作候補を選べます。`--apply`を指定すると、同一内容をSHA256ごとに一度保存し、開発共有からの復元を確認してからローカルのbundleを整理します。公開済みcatalogと、再生成の入力として個別に登録したbundleはローカルに保持します。旧catalogの作業先に復元用の `CatalogArchive.json` が残ります。

旧作業を退避する際は、`resource_storage.py --replay-inputs-only --output <証跡フォルダー>`で採用版と保持中の制作工程が利用するローカル入力を確認できます。

```powershell
& .\tools\asset-authoring\Invoke-UnityAssetBuild.ps1 -Cleanup `
  -GuiProjectPath '<Projectのパス>' -ReferencePath '<参照JSON>' `
  -MaxAgeDays 7 -MaxRetainedBytes 20000000000

& .\tools\asset-authoring\Invoke-AssetAuthoring.ps1 -Cleanup `
  -OutputRoot '<出力先>' -ReferencePath '<参照JSON>' `
  -MaxAgeDays 7 -MaxRetainedBytes 20000000000
```

完了したジョブの成果物とUnityへの取込用コピーは別に整理します。取込用コピーも保持する場合は、その`Assets`フォルダーを参照または保持対象に指定します。

Unityの旧ジョブは、launcherのmarker、ジョブID、入力ハッシュと、workerが定める出力先を照合します。終了した生成プロセスの未完了ジョブも所有範囲を照合して整理します。完了後にUnityが作成した`.meta`は、登録済みのasset・フォルダーに対応し、標準形式とGUIDを持つものを同時に整理します。

Unityの容量予算は、登録した成果物・取込用コピー・セッションの保持量を対象にします。`Result.json`には、予算対象量、Project全体の残存量、`Library`キャッシュ、未登録データの量を記録します。

既定は整理候補の確認で、`-Apply`で削除します。`-KeepLatest`は既定2件、0で件数による保持を行いません。期限・容量の0は制限なしです。参照中・明示保持・稼働中のデータと、所有範囲や終了状態を確認できない出力を保持します。古いBlender出力の成功ポインターも対象と一緒に整理します。参照JSONは`{"schemaVersion":1,"paths":["<保持する入力>"]}`の形式で、相対パスはJSONの場所を基準にします。

## ゲーム内検証

ゲームへ組み込む際は[実ゲーム回帰テスト](../game-test/README.md)の手順で、次を確認します。

- 寸法、向き、裏面カリング、shader、影、材質、装備位置
- 関節・Animatorの対応、動作の遷移、攻撃・詠唱・移動とエフェクトのタイミング
- 地形との接触、当たり判定、ポートレート
- セーブ読み込み後の復元、マルチプレイ同期
- AssetBundleの読み込み・再生とリソース解放
