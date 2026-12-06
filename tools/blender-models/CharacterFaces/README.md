# キャラクターモデルの制作

`production.py`が顔の変形、法線・接線、全表情フレーム、描画を担当し、`build_models.py`が現行bundleの抽出、共有部品の生成条件、Unity入力を管理します。共通の実行・検証方法は[資産制作](../../asset-authoring/README.md)を参照してください。生成ソースとこのREADMEはGitで保持し、元bundle・native packet・入力と生成結果は追跡しない作業先へ分けます。

## 顔の生成

対象の原本、描画部品、骨格の範囲を制作データで指定します。輪郭の調整量と肌の細部は原本ごとに持ち、NPCの年齢や各形態の特徴に合わせます。

顔の造形を変更するときは、対象の原本をBlenderへ読み込み、頬から顎への輪郭と各パーツの位置を正面・斜め・側面で確認します。[キャラクターメッシュの制作手順](../../asset-authoring/README.md#キャラクターメッシュの制作)で、既存の表情と首の接続を持つメッシュをUnityで保存し、ゲームの描画で確認します。

最初に頭蓋・頬・顎・首の基礎形状を整え、眼球とまぶた、唇と口内の接続を確認します。正面・斜め・側面を同じカメラ条件で比較してから、表情、LOD、材質へ進みます。造形には各キャラクターのゲーム内の中立姿勢を使います。`captured_neutral_pose`で頭部の参照先、全描画部品の頂点数と骨の順序、変形ウェイトを照合し、`reference_pose_surface_to_rest`で頂点ごとの骨ウェイトを使って保存時の座標へ戻します。造形ガイドは元メッシュの頂点・骨・座標系と対応させ、`production.py`が接触面、共有部品、表情フレームへの適用を管理します。年齢、肌色、化粧、傷などの選択値はゲームが管理します。

造形ガイドには、まぶたの接触面、眼球、まつ毛と首の接続部を保護範囲として宣言します。低LODと表情フレームにも同じガイドを適用し、付属パーツを動かす場合は元の三角形との対応を指定します。変形との境界は周囲の頂点へ滑らかにつなぎます。

制作済みの顔で目の開口が狭まった場合は、`refine-native-faces --restore-ocular-sockets`で各LODの目の周囲を原本の形に合わせます。まぶたを動かす頂点には、制作済みの表情と骨の設定を使います。

制作済みの顔で顎先や顎下に段差が出た場合は、`refine-native-faces --fair-current --chin-only`で輪郭を整えます。表情の変位と首の接続点は各LODで保持します。

`face-designs.json`には、種族・性別・フェイスタイプと個々の原本の輪郭、頬、鼻、口、顎の調整量をミリメートルで保存します。`compile-face-designs --census <原本Mesh>/Census.json --reference-index <参照姿勢JSON> --fixtures <対象一覧JSON> --output <新しい出力先>`で、各原本と参照姿勢に対応した`Profiles.json`を作ります。参照姿勢にはゲーム内の中立姿勢と原本prefabの姿勢を使い、`coordinateDomain`で座標系を記録します。上下の唇が接する範囲は一体として移動し、眼球とまぶたの接触面を保ちます。

造形用の原本は、元bundleからMeshの数値データを直接取り出します。`extract --native-index <元資源の対応表JSON> --census <元モデル一覧JSON> --output <原本Mesh>`で取得し、以降の`--census`には`<原本Mesh>/Census.json`を指定します。描画部品と骨の対応、元bundleのSHA256とMeshの物理IDを記録します。

独立したキャラクター資源へ顔を組み込む場合は、次の引数を使います。元資源の材質、髪、装備と首の接続を引き継ぎ、造形ガイドを適用した候補を作ります。

```text
--workspace <作業先> refine-native-faces --source <元の組み立て済み資源> --native-index <元資源の対応表JSON> --census <原本Mesh>/Census.json --profiles <造形ガイドJSON> --output <候補資源>
```

採用済みの造形を改めるときは、`--previous-profiles <採用元のProfiles.json>`を加えます。原本に対する新旧ガイドの差分を適用し、制作済みの首の接続、低LOD、付属パーツ、表情の補正を引き継ぎます。

頭部の骨ウェイト、変形フレームと首の形状をゲーム原本へ戻す場合は、`restore-native-surfaces --source <制作済み資源> --native-index <原本索引JSON> --census <原本Mesh>/Census.json --designs <顔の設計JSON> --assets <対象名 ...> --output <新しい入力先>`で`Plan.json`と`BuildPlan.json`を作ります。顔の造形を保持し、設計の`surfaces.renderers`から原本のprefabとMeshをたどります。原本にない変形フレームを除く場合は、各設計の`nativeRecovery.discardNonNativeChannels`にrenderer名とフレーム名の一覧を指定します。`nativeRecovery.passes`は曲面の分割回数です。生成したレシピをUnityでコンパイルし、[体格補正](#体格補正)の`restore-native-surfaces --plan ... --report ...`で新しい資源へ収めます。

輪郭の変形は、制作済みの曲面に追加された頂点へも連続して伝えます。同じ位置のUV境界は首の保護範囲を共有し、全変形フレームで接続と法線・接線を照合します。LODごとの造形ガイドも、物理フレームの復元元を同じ原本モデルのLOD0に結び付けます。

`contactUnits`の`ownership`に`native-rim`を指定すると、元モデルの口の接触縁を一体で動かし、周囲の肌には曲面の変形を連続して伝えます。

肌の細部は`face-designs.json`の`surfaces`で指定します。各原本の`sourceContentKey`、renderer、材質slot、shaderのチャンネル形式と骨格の範囲を照合し、色素と法線の残す強さ、処理する細部の物理寸法を宣言します。肌色や固有の模様を保ち、強く焼き込まれた陰影としわ・毛穴の描写を原本ごとに調整します。共有テクスチャには同じチャンネルの指定を揃えます。

`domain.protectPrefixes`で眉や唇などの組織を保護します。保護する範囲を絞る場合は、`protectSurfaceRadiusMetres`に同じprefixと内側・外側の半径を指定します。骨格のbindpose原点からの距離をsource prefabのメートル単位で求め、実際の三角形上のUVサンプルで保護の強さを計算します。

UVで分かれた組織は`protectSourceCharts`で保護します。原本Meshのfingerprintごとに`sourceTriangle`アンカーを指定し、元のindexで辺を共有するUVチャート全体を選びます。頭部の復元や再分割後は、`refine-skin-surfaces`がCensusと復元記録を使い、原本のUVとindexed chartに対応する三角形へアンカーを移します。各LODの原本と材質slotを個別に照合し、制作元の宣言と導出した対応を記録します。

法線の細部は`normalRetain`と`normalRadiusMetres`、より細かい肌の粒度は`microNormalRetain`と`microNormalRadiusMetres`で調整します。法線画像に残った広いくぼみや隆起は、より大きい半径の`macroNormalRadiusMetres`と`macroNormalRetain`で調整します。各帯域の保持率は0〜1で指定します。色素画像の線状の描写を残す強さは`pigmentCoherenceRetain`、それより細い線は`pigmentFineCoherenceRetain`で指定します。設定の改訂は記録された元画像から計算し、前回の平滑化を重ねません。制作ソースを保存し、再実行と再検証に使います。

`normalFinishing`でシェーダーごとに法線の帯域を調整できます。ドラゴンボーンの頭部は鱗の細部を保ち、広い範囲の陰影を整えます。

広い陰影は`luminanceRegions`で対象の肌、隣接する参照の肌、保護する模様を指定します。各範囲は`native-rest-prefab-dcc-metres`の座標と楕円体で定義し、元の三角形とUV上で照合します。本人の参照範囲から低周波の明るさを補います。黒く焼き込まれた肌は`reconstruction: adjacent-low-frequency-rgb`で隣接する肌のRGBを参照します。`detailRetain`は0で範囲内の細部を滑らかにし、1で前段の肌調整後の細部を保ちます。

頭皮など、離れた領域から基準色を求める場合は`reconstruction: reference-mean-rgb`を指定します。参照する本人の肌のRGBを実表面の面積で重み付けし、対象領域の基準色に使います。対象の低周波成分は`sourceLowFrequencySigmaMetres`、補正の強さは`strength`、変化の上限は`maximumLinearRgbDelta`で指定します。局所参照用の`referenceSigmaMetres`は使いません。

毛穴や細かな色むらを保ったまま目の下などの色調を揃える場合は`reconstruction: paired-mean-rgb`を指定します。対象と参照の実表面で平均RGBを求め、その差を`strength`と`maximumLinearRgbDelta`で制御します。

同じ体積にある肌と口内は、楕円体の`surfaceNormal`と`normalRange`で分けます。法線は元のrendererからprefab座標へ変換し、指定した内積の範囲で選択の強さを滑らかに補間します。参照する画像の支持範囲は対象全域で照合します。

```text
--workspace <作業先> refine-skin-surfaces --source <制作済み資源> --census <原本Mesh>/Census.json --plans <face-designs.json> --output <新しい候補>
```

`--channels color`または`--channels normal`で制作するチャンネルを選べます。省略時は両方を対象とします。再開時は同じ選択を指定します。

採用済みの色に`luminanceRegions`だけを適用する場合は、`--channels color --luminance-only`を指定します。

制作時に元の画像形式と全mipを扱い、範囲外のブロック、材質アルファ、法線の保持チャンネル、samplerを照合します。生成した肌のmipは完成bundleに収め、再読み込みした全mipを制作結果のハッシュと照合します。共有資源の画像を対象rendererの材質へ収める場合は、`bind-skin-surfaces --source <同じ制作元> --fields <作成した資源> --output <最終候補>`を使います。共有元の画像は保持します。専有化済みの画像を調整した出力は、そのまま表示候補として使います。

元画像の資源はSHA256で照合します。参照先が移動した場合は、制作元catalogにある同じ資源から読み取り、候補の計算入力へ対応を記録します。

元メッシュ上の計算と画像サンプルには、処理ごとの共通メモリ上限内で別々のキャッシュを使います。材質やmipが変わっても同じ座標系の幾何計算を再利用し、画像サンプルはそれぞれのsamplerで計算します。

中断した材質の収録は`bind-skin-surfaces --resume`で再開できます。

角は、同じ骨格の顔と対応付けます。`face-designs.json`の`attachments`で、皮膚の材質に応じた根元の形状と光沢を指定できます。`prepare-attachment-inputs --source <catalog> --native-index <原本一覧> --output <制作先>`でUnity入力を生成し、共通のUnityビルド入口に`Plan.json`の`recipes`を渡します。`bind-attachments --source <同じcatalog> --plan <Plan.json> --report <Unityのreport> --output <新しい候補>`で収録します。

根元の余剰面は`trimRootRadii`で除き、接合ループを支持面へ収めます。LOD固有の変形チャンネルを持つ原本は、`sources`の`sourceLods`で参照するLODを指定します。

頭部と身体の接続には、実際の表示から得た`head`と`body`の組を`finish-skin-interfaces --source <制作済み資源> --contexts <組み合わせJSON> --output <新しい候補>`へ渡します。全LODの接合点、骨のウェイト、変形フレームと、肌色・法線・散乱光の画像を合わせます。`pigmentReference`は身体の色に合わせる`body`と、顔固有の色を残す`source`から指定します。同じ画像とsamplerを使うLOD材質は一つの生成結果を共有し、既に専有している画像はその参照先で更新します。

胴につなぐメッシュと接続用の肌テクスチャは装備を変えた状態でも共に使います。旧版の装備判定で接続用の画像が置き換わった資源は、`finish-skin-interfaces --source <制作済み資源> --repair-covered-materials --output <新しい候補>`で復旧できます。

`finish-skin-interfaces --source <制作済み資源> --repair-body-frames --output <新しい候補>`は、全身型の各LODで、体格変形時も滑らかにつながる頂点の法線を揃えます。

衣装から肌が突き出る箇所は、ゲーム内で記録した姿勢と装備のプレハブを指定して補正します。`fit-garments --source <制作済み資源> --pose <姿勢JSON.gz> ... --equipment <プレハブのアドレス> ... --clearance <肌との間隔> --maximum-offset <補正の上限> --output <新しい候補>`を使います。距離の単位はメートルです。体格や表示距離によって着用時の形状が変わる場合は、それぞれの姿勢を渡します。

補正済みの衣装の裏地と装飾を整える場合は、基準姿勢を含む`--selection`と`--self-layers --lining-only`を指定します。

既存の衣装補正で襟や縫い目が伸びた場合は、同じコマンドに`--repair-rest --source <制作済み資源> --maximum-offset <補正の上限> --output <新しい候補>`を渡します。元メッシュの辺の長さを基準に補正の差を制限し、関連する布の変形データも更新します。元の形状と着用時の輪郭をBlenderとゲームで確認します。
衣装同士が貫通する場合は、同じ装備のレンダラーを `--layer <レンダラー1> <レンダラー2>` で指定します。`--selection` のJSONには、`equipment` に装備ごとの姿勢一覧を、`layerReferences` に各姿勢と対応するバニラ標準体格の記録を指定します。重なり方はバニラの記録から判定します。レンダラー名の末尾の `_LOD番号` を省くと、各表示距離で対応する組み合わせを使います。

同じ入力に`--resume`を付けると、完了分の保存内容を照合して再利用し、未完了分だけを生成します。制作コードは版ごとに保持します。圧縮誤差は`skinInterfaces.precisionReview`に記録し、実表示での確認に使います。

生成したmipを完成bundleへ直接組み込み、保存後に材質の設定と画像データを照合します。旧形式で残った途中bundleと生mipは、再開時に完成データとの一致を確認して削除します。未完了の作業先で`--resume --compact-only`を指定すると、この整理だけを実行します。

NPCの組には、実際の服装で取得した表示記録を`display`の`path`と`sha256`で指定します。身体が服で隠れる場合は、首と胸元の元の形状を保持します。表示記録の身体が存在する組だけを接合補正へ渡します。

画像は元の保存形式を使い、DXT1で表せない連続したアルファ値が必要な場合はDXT5へ変換します。変更しない領域のRGB・アルファと、全mipの保存後の値・容量を照合します。

作業先には`tools/asset-authoring/workspace/`または`tools/game-test/artifacts/`内の実行フォルダーを指定します。以下の`<作業先>`はすべて同じ場所です。最初に`capture --destination <原本フォルダー>`で元のcatalogを保持し、共通引数`--source-directory <原本フォルダー>`でその原本を指定します。

制作記録の確認には`inspect-resource-metadata --assembly <JSON> --fields <項目名 ...>`を使います。指定した項目と、読み取った原本のSHA256・サイズを返します。

| 工程 | コマンドの引数 |
| --- | --- |
| 対象の抽出 | `--workspace <作業先> scope --scope editable --output <作業先>\Selection.json` |
| 現行Meshの読み取り | `--workspace <作業先> --source-directory <原本フォルダー> extract --selection <作業先>\Selection.json --output <作業先>\CurrentHumanoids` |
| 顔・目・まつ毛・口内の生成 | `--workspace <作業先> generate --profiles <造形ガイドJSON>` |
| Unity入力の作成 | `--workspace <作業先> prepare --generation <作業先>\ModernHumanoids\Index.json --destination <作業先>\UnityInput` |

各行は`build_models.py`に渡す引数です。`extract`と`prepare`には既存のUnityPy環境、`generate`にはBlender同梱Pythonを使います。

```powershell
& .\tools\asset-authoring\workspace\Python\Scripts\python.exe `
  .\tools\blender-models\CharacterFaces\build_models.py <引数>

& .\tools\asset-authoring\workspace\Tools\blender-4.5.9-windows-x64\4.5\python\bin\python.exe `
  .\tools\blender-models\CharacterFaces\build_models.py <引数>
```

全身メッシュのNPCは`scope --scope npc`で選び、抽出先を`CurrentNpcHumanoids`にして`generate-npc --profiles <造形ガイドJSON>`を実行します。出力は`ModernNpcHumanoids/Index.json`です。どちらの生成も、同じ造形ガイドと部品の適用処理を使います。

`extract`は指定したcatalogのMeshを全チャンネルとフレームから再構成し、canonical fingerprintを照合します。`prepare`はその原本と生成Meshから、参照されているTexture・未変更MeshだけをUnityレシピへ収めます。Unity側では作成、保存、bundle再読み込みの数値と元資産のデータを照合します。

Unityの共通入口`Invoke-UnityAssetBuild.ps1 -MeshRecipePath`には、`Plan.json`の`jobs[].recipe.path`を配列で渡せます。8件程度ずつ実行すると、個別bundleと個別の照合結果を維持したまま`BuildPipeline`の呼び出しをまとめられます。完了したbundle、SHA256、子reportのパスを記録して中断箇所から再開します。

`Invoke-ModelBuild.ps1 -PlanPath <Plan.jsonの配列> -OutputDirectory <完了結果の保存先> -GuiProjectPath <Unity project> -UnityPath <Unity.exe>`は、共通入口でレシピをまとめて処理し、`Actual.json`と`unity-report.json`に結果を保存します。同じ引数で再開できます。プランを変更した場合は新しい保存先と`-ReuseResultPath <前回のActual.json>`を指定すると、制作入力・Editor・成果物を照合して一致するレシピを再利用します。`-ValidateOnly`でプランと入力を検査できます。途中で停止する場合は保存先に`STOP`を置き、現在の組とEditorの終了を待ちます。再開時は`STOP`を除去します。

Unity CLIが既定の場所に見つからない環境では、`-UnityCliPath <unity.exe>`で認証済み環境のCLIを指定します。

`finalize --plan <Plan.json> --results <完了結果.json> --destination <候補catalog>`で、生成したbundleのMesh fingerprintと参照先を照合し、新しいcatalogへまとめます。複数のPlanは`--plan`を繰り返して指定します。

## 体格補正

体格スライダーの補正基準は`SolastaUnfinishedBusiness/BlenderModels/BodyShapes/`で管理します。各骨の座標と変位、ウェイト、補間範囲を保存し、MOD起動時に読み込みます。基準を更新するときは、元資源から抽出した全サンプルと補間結果を照合します。

衣装の寸法基準となる素体は、元の頂点・三角形・骨のウェイト・変形フレームを保持します。制作済みの追加面をゲーム原本へ戻すときは、原本の資源索引から実際のprefabとrendererをたどり、参照先Meshの数値packetを共通Meshレシピでコンパイルします。復元planには索引と現在のcatalogのSHA256、資源キー、rendererの相対path、参照先Meshのbundle・SHA256・物理ID、現在のMesh fingerprintを指定します。

`--workspace <作業先> restore-native-surfaces --source <制作済み資源> --plan <復元対象JSON> --report <Unityの結果JSON> --output <新しい候補>`で組み込みます。rendererの骨順とbind pose、原本packetの全フィールド、コンパイル・保存後のMesh fingerprintを照合し、材質・renderer・他のobjectの保持も確認します。

頭部と胴体の境界は、共通の骨・bind poseと元の接合点から対応を決めます。LODごとに頂点数が異なる境界は、`generate-skin-boundaries --rebuild-collars --inputs <入力JSON> --destination <新しい出力先>`で接合部を再構成します。胴体側の頂点、骨のウェイトと変形フレームを引き継ぎ、頭部のUVに合わせた法線テクスチャを用意します。入力には全LODの原本、骨の順序と実際のサンプラー設定を指定します。

## 手足の生成

`generate-extremities`は、元の頂点・UV・骨のウェイト・変形フレームを保ち、手足の曲面へ頂点を追加します。入力JSONの`rows`には、部品名`id`、`part`（`Hands` / `Feet`）、`lod`、`source={path,sha256}`、`sourceFingerprint`、`rendererToPrefab`を指定します。

```powershell
& <NumPyのあるPython> .\tools\blender-models\CharacterFaces\build_models.py `
  --workspace <作業先> generate-extremities --inputs <入力JSON> --output <新しい出力先>
```

出力は部品名の`.json.gz`、追加頂点の対応表、`Generation.json`です。Unityへの入力には共通のMeshレシピを使います。

## Main テクスチャの生成

`material_fields.py`がUV境界の接続、Mainの色調とmipを計算し、`build_models.py`が入力照合とTaskの保存を担当します。入力JSONのfile参照は、そのJSONからの相対パスまたは絶対パスとSHA256で指定します。

元BC3 cacheを作る場合は、UnityPyとtexture2ddecoderを使う既存環境で次を実行します。入力にはsource bundleのSHA、CAB/PPtr、元encoded SHA、元texture metadataを指定します。

```powershell
& <UnityPyのあるPython> .\tools\blender-models\CharacterFaces\build_models.py `
  --workspace tools/game-test/artifacts/face-main-inputs extract `
  --material-inputs <native入力JSON> --output tools/game-test/artifacts/face-main-inputs
```

生成した`NativeBc3.json`を`nativeBc3Authority`へ指定し、NumPyを使う既存環境で実行します。

```powershell
& <NumPyのあるPython> .\tools\blender-models\CharacterFaces\build_models.py `
  --workspace tools/game-test/artifacts/face-main-source generate-materials `
  --inputs <入力JSON> --maximum-sources 1 `
  --stop-file tools/game-test/artifacts/face-main-source/HoldRequested.flag
```

`BodyMain`はBody原本のpacket、bone順序、Forearms・Hands・Feetの全LOD保護範囲を照合し、`IndependentBodyMain.json`へ結果を記録します。`HeadMain`はHead/Body fingerprint、LOD、sampler source input key、Head Main encoded SHAでIndexの1行を選び、完成したBody Mainを入力にします。

HeadはLOD0を先に生成し、その`Coefficient.json`のpath/SHAをLOD1/2の入力へ指定します。`--maximum-sources`は新しく作るsource数です。入力と出力が一致する完了sourceを再利用します。`--stop-file`へ指定したファイルを作ると、現在のsourceの完了後に停止します。

`HeadMain`の`tonePolicy: regional-head-bone-v1`は、元のHead骨と子骨の影響率で顔と首を滑らかに分け、それぞれの正面表面を同じBody色へ校正します。領域の係数とUV上の影響率を記録し、LOD1/2もLOD0の係数を使います。省略時の`uniform-v3`は従来入力の再生成用です。どちらも同じ色変換式とC1接続を使います。

`MaterialPreparation.json`のTaskをUnity制作入口へ渡し、検証結果とともにcatalogへ組みます。肌色・年齢・傷・フェイスペイントはゲーム側の選択値を使います。

## キャラクター資源の組み立て

`assemble-resources`は、制作済みの骨格・外観部品・顔のアニメーション制御・装備材質を、依存する資源とともに候補catalogへまとめます。参照先を更新し、Textureの圧縮データと各オブジェクトの値を保存後に照合します。

```powershell
& .\tools\asset-authoring\workspace\Python\Scripts\python.exe `
  .\tools\blender-models\CharacterFaces\build_models.py `
  --workspace <作業先> --source-directory <Meshと材質のcatalog> assemble-resources `
  --prepared-parts <部品の制作結果JSON> --native-index <元資源の対応表JSON> `
  --native-catalog <ゲームのStreamingAssets\aa\catalog.json> `
  --material-definitions <装備材質の定義JSON> --output <候補catalog>
```

部品の制作結果には、各bundleのパスとSHA256、元bundleとの対応、rendererごとの材質パラメーター、参照するMesh・材質catalogのbundleを記録します。元資源の対応表は、bundleのCAB・ファイル名・prefabのアドレスを持ちます。装備材質の定義JSONには`material`を持つレコードの配列を指定します。

組み立て結果は作業先の`ResourceAssembly.json`、候補catalogの宣言は出力先の`CharacterModels.manifest.json`へ保存します。

`repair-resource-bone-orders --source <組み立て結果の作業先> --native-index <元資源の対応表JSON>`は、全prefabの骨対応を元メッシュの骨名ハッシュと照合します。並びが異なる描画部品を修正し、頂点、ウェイト、結合行列、材質、追加した骨スロットを保存後に照合します。`--audit-only`は照合結果だけを出力します。

`repair-resource-preloads --source <制作済み資源の作業先>`は、各assetの実際の参照先からbundleの先読み情報を再構成します。保存後に参照範囲と他のオブジェクト・streamを照合します。`--resources <catalogのsource ...>`を指定すると、選んだ資源を含むbundleを対象にします。

顔と肌の仕上げは、造形ガイド、全prefabの対応表、元の表情チャンネルを使って実行します。制作した顔と付属部品を組み立て済みの首へつなぎ、接続頂点とフレームを保ちます。顔の色・濃淡・滑らかさは元のテクスチャを使い、Headと首の骨ウェイトに沿って首・胸の校正結果へ補間します。校正済みのBC7ブロックを保持し、顔のRGBと材質アルファを独立したパレットでも符号化して、保存後の復号値を原本と照合します。

```powershell
& .\tools\asset-authoring\workspace\Python\Scripts\python.exe `
  .\tools\blender-models\CharacterFaces\build_models.py `
  --workspace <候補作業先> prepare-appearance-resources `
  --source <組み立て済み資源の作業先> --native-index <元資源の対応表JSON> `
  --census <元の顔のCensus.json> --material-contexts <材質の対応表JSON> `
  --profiles <造形ガイドJSON> `
  --tone-inputs <元の色校正Taskの作業先> --authoring-sources <制作原本catalog>
```

`GeometryPreparation.json`に完了した形状と入力を記録します。同じ入力で再実行すると形状を再利用し、色の処理から続けます。人型以外の形態と元のパレットは、対応表で区別して保持します。

`refine-skin-surfaces --channels color --chart-seams` は、同じ表面を共有するUVチャートの境界で、現在の肌テクスチャの色をなじませます。

キャラクターとモンスターの凹凸や光沢は、`retone-materials --source <制作済み資源> --model-presets <材質設定JSON> --output <新しい候補>`で調整します。[creature-materials.json](creature-materials.json)で肌の主法線、髪と髭の凹凸・色のコントラスト、モンスター固有の調整量を指定します。共通処理が各LODの材質と共有先を照合します。

## モデル資源の配布

採用するカスタムキャラクターモデル資源を変更したときは、実ゲームで確認したモデルパックをGitHub Releasesへ公開し、MODに同梱するmanifestと配布パック一覧を同じ版へ更新します。

配布パック一覧と候補manifestをMOD同梱先へ反映し、正式ビルドと実ゲーム検証を行います。`release_resources.py stage --native-result <Result.json>`はその検証結果を照合し、未転送の分割ZIPを1本ずつ作ってGitHubの下書きへ転送します。GitHub上のSHA256が一致すると作業先のZIPを解放します。配布タグをプッシュした後、`publish --commit <コミットSHA> --native-result <Result.json>`でタグ先の同梱ファイル、下書き、実ゲームの全bundle照合記録を検査します。公開してすべてのダウンロードURLを確認した後、旧版のモデル配信を削除します。旧版も配信を続ける場合は`publish`に`--keep-older`を付けます。

`package-resources`は、manifestに載るbundleを分割ZIPにまとめ、`CharacterModels.packs.json`と公開設定の`CharacterModels.release.json`を作成します。

```powershell
& .\tools\asset-authoring\workspace\Python\Scripts\python.exe `
  .\tools\blender-models\CharacterFaces\build_models.py `
  --workspace <配布作業先> package-resources `
  --manifest <候補catalog>\CharacterModels.manifest.json `
  --output <パック出力先> --release-version <年.月.日.連番> --index-only
```

配布パック一覧をmanifestとともにMODへ同梱し、分割ZIPを一覧のURLへ配置します。モデルbundleは生成物として管理します。ゲーム側は最大4パックを並行して取得し、一覧のSHA256を照合して展開します。中断した取得は保存済みの位置から再開し、検証済みの内容を再利用します。保存先は`Mods/SolastaUnfinishedBusinessContent/CharacterModels/`です。

前回と同じ分割構成を使う場合は、`package-resources`と`stage`に `--previous-manifest` と `--previous-packs` を指定します。内容が一致するZIPも今回の配布先に配置します。描画材質の登録を削除する場合は、`--retire-render-material` に登録キーを指定します。

候補の再ビルドでは、`--local-pack-cache <前回の分割ZIPのフォルダ>`で入力と全収録ファイルを照合し、同じZIPをハードリンクで共有します。再利用したZIPは今回の配布先に登録されます。

整理した分割ZIPが必要になった場合は、同じ入力で `package-resources` を実行すると、配布パック一覧に記録されたSHA256と一致する欠落分だけが復元されます。

`--index-only`では一時ZIPを1本ずつ作って配布パック一覧を検証します。同じ入力で再開した場合はbundleのSHA256を照合し、配布パック一覧を再利用します。

分割ZIPを共有フォルダーへ移した後は、`stage --archived-packs <ZIPの保存先>`を使います。既存の配布パック一覧と各ZIPのSHA-256を照合し、保存先から直接アップロードします。

配布ファイル名、タグ、配布先、リリース名と説明は、[resource-package.json](resource-package.json)で管理します。公開には生成した公開設定を使い、`validate_resource_release`でこの設定との一致を検査します。


## 採用と保持

採用前に同じカメラ・姿勢の比較、共有部品、まばたき、口の表情、髪・ヒゲ・首との接続、外観の選択と復元を実ゲームで確認します。bundleの置換は同じフォルダーに新しいファイルを作り、directory entryを置き換えます。

確認後に`publish --catalog <候補catalog> --expected-current-sha256 <現在のmanifestのSHA256>`で反映します。原本catalogは共通引数`--source-directory`で指定します。採用前の原本と候補を照合し、bundleを置換してからmanifestを更新します。途中で失敗した場合は原本へ戻します。

`publish --validate-only`で採用前の照合を実行し、`PublicationValidation.json`へ結果を保存します。

同じ作業先では、入力・制作コード・保存出力が一致する肌の再計算結果を再利用します。採用済み原本もbundleのSHA256を照合し、変更された資源を検証します。

公開名は原本モデル・部位・各モデルのLOD・用途で決めます（例：`human_male_af-as-ca-ho_hands_lod0-1_pn.bundle`）。原本の対応表を`capture`または`publish`の`--name-source-metadata <原本inventory.json>`で指定すると、既存の共有名を保ち、ハッシュ・連番を付けずに名前とmanifest参照を同時更新します。同名衝突は原本との対応を示して停止します。ハッシュは検証用メタデータへ残します。

制作コード、元bundle、NativeSources、採用catalog、品質の記録、代表プレビューを保持します。抽出Mesh、数値レシピ、Unity取込用コピー、失敗・旧候補は、採用結果と原本への参照を確認した後に[共通の整理手順](../../asset-authoring/README.md#作業データの整理)で整理します。

制作・検証用の作業フォルダーでは、大きなJSONを保存時にNTFS圧縮します。制作記録のSHA256と参照パスを維持したまま読み戻せます。

### 旧catalogの整理

採用候補、原本、継続する制作入力、比較画像を保持対象JSONへ登録します。完了した旧catalogを `plan-resource-retirement --retire-directory <旧候補> --reference <保持対象JSON>` へ渡すと、共通の `--workspace` に `PayloadRetirementPlan.json` を作成します。複数の旧候補は `--retire-directory` を繰り返して指定します。保持対象に含まれるファイル・フォルダーと制作記録は残ります。

作成した一覧を[証跡の整理ツール](../../game-test/README.md#証跡の容量管理)へ渡し、対象と容量を確認してから `-Apply` で削除します。新しい候補を採用した時点で旧候補を整理し、完了した候補の全コピーを保存し続けないようにします。

## Main fieldのBC7保存と再読取

`generate-materials`の完了したRGBA全mipとbinary maskを`prepare-material-codec`へ渡します。
この工程は画像Importerを通さず、既存mipをBC7 Best100で一度encodeします。
`UnityAssetBuild/MaterialFieldBc7.cs.in`がEditor処理を担当し、生成結果を全mipで保存・再読み込みして照合します。

codec入力JSONには`schemaVersion=1`、privateの`name`、`tasks`（1～32件）、
`ownerSource`、`nativeAssetAuthority`、`ageScalars`、`scalarAuthority`、
`scalarAuthorityProof`、`holdFile`を指定します。各Taskは完了`Preparation.json`の
`preparation={path,sha256}`と`id`で選びます。既存native BC7 controlを再利用する
場合だけ、`nativeControl={input:{path,sha256},report:{path,sha256},id}`を加えます。

```powershell
python .\tools\blender-models\CharacterFaces\build_models.py --workspace <作業先> `
  prepare-material-codec --inputs <codec入力.json> --destination <新batch>

powershell -File .\tools\asset-authoring\Invoke-UnityAssetBuild.ps1 `
  -UnityPath <Unity.exe> -GuiProjectPath <既存の制作project> `
  -MaterialFieldInputPath <新batch/Input.json> -StartBackgroundEditor -TimeoutSeconds 600

python .\tools\blender-models\CharacterFaces\build_models.py --workspace <作業先> `
  verify-material-codec --inputs <新batch/Input.json> --report <新batch/Result.json> `
  --output-directory <新batch>
```

準備には既存のNumPy環境、圧縮payloadの独立再読取には既存のUnityPy環境を使います。
入力の検査には`-ValidateOnly`を指定します。`holdFile`でpack間の停止を指定できます。
Editorの起動、排他、通常終了、専有する一時source・assetの清掃は共通入口が管理します。
workerの更新には`-InstallGuiWorker`を付けます。再実行には新しい出力先を指定します。

`verify-material-codec`は実bundleの全圧縮byte範囲と計測済みGPU hashを照合し、
`SavedBundleValidation.json`と`ProductionBundleValidation.json`を保存します。
`strictAcceptance`にはmask内の検査値を記録します。

既存BC7とformat・寸法・全mipの長さが同じMainは、次の共通入口で元bundleのresS範囲を置き換えます。

```powershell
python .\tools\blender-models\CharacterFaces\build_models.py --workspace <制作workspace> `
  prepare-resource-spans --inputs <span入力.json> --destination <新catalog作業先>
```

入力には原本manifestとHead source authorityの`{path,sha256}`、変更する全typed keyの
`targets`（実codecのinput・report・完了記録）、同居する保持対象も含めた`priorGpu`、
`expectedHeadMainFields`、`holdFile`を明示します。変更対象のCAB/PPtr・全圧縮mipと、
それ以外のbyte範囲を原本と照合し、`texturePayloadClosure`へ結果を記録します。

DXT5／CrunchのBody atlasは、mesh batchの`encodedTexturePatch`で保存・再読み込みします。

首と胴体の接続には、素材生成で使う共通の対応頂点と骨格を使います。次の入口で、LOD0の接続位置・ボーン重み・物理フレームをそろえたmeshレシピを生成します。生成済みの法線テクスチャがある部品は、その基準となる法線・接線を保ちながら胴体の変形に追従させます。

```powershell
python .\tools\blender-models\CharacterFaces\build_models.py --workspace <制作workspace> `
  generate-skin-boundaries --inputs <接続契約.json> --destination <新しい出力先> `
  --material-catalog <保持したモデル・素材カタログ.json>
```

出力の`Preparation.json`にレシピと元データの対応を記録します。レシピのビルドには[資産制作のmesh batch](../../asset-authoring/README.md)を使います。

肌色の基準は各資源の`pigmentReference`で指定します。`finish_resource_pigments`は、各LODの原本と現在のUV・ボーンの順序を使い、眉や唇などの濃淡と材質アルファを保ちながら肌色を合わせます。焼き込まれた陰影やしわ・毛穴は、顔の生成で指定した`surfaces`に沿って原本ごとに調整します。

肌色の補正後は、`finish-skin-lods`でLOD0の首の肌模様を低LODの実際の表面へ転写します。共通のbind poseで対応する三角形を求め、各LODのUVへ焼き込みます。顔側のRGBを保持し、対象の圧縮ブロックと全mipを保存後に照合します。

```powershell
python .\tools\blender-models\CharacterFaces\build_models.py --workspace <新しい出力先> `
  finish-skin-lods --source <肌色補正済みworkspace> `
  --geometry <PigmentCorrections/SavedLodGeometry.json>
```

髪とひげは、prefabの実際のLODGroupと描画部品から検査します。`complete-groom-frames`は、下位LODに残った無地の素材へ同じグループの仕上げ済み素材を割り当て、元のUVチャートと毛流れから描画用データを生成します。髪色を反映するパラメーターも各LODの描画部品へ設定し、保存後に照合します。

制作済みの取付点を使って髪とひげの揺れ幅を調整するには、`refine-groom-frames --source <資源> --output <候補> --cloth-continuity-only --preserve-cloth-attachments`を使います。ターン中の輪郭と毛先の動きを、プレイヤーとNPCの両方で確認します。

```powershell
python .\tools\blender-models\CharacterFaces\build_models.py --workspace <新しい出力先> `
  complete-groom-frames --source <仕上げ済みworkspace>
```
