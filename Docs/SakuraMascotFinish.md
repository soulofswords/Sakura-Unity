# Sakura starter mascot • Unity rendering and face rig

Scope is the built-in @sample/SakuraMascot/Sakura.model3.json. The runtime constructs the avatar from the existing MascotSample.bytes archive. No prefab is involved. External Live2D models, the VTube Studio copy, the PSD, the native MOC3, atlas files and shared SDK shaders are unchanged.

## Controls and parameters

The Unity starter loads with accessories on. The existing VTube metadata maps 7 to Glassesoff.exp3.json (ParamGlasses), 8 to Glassesdown.exp3.json (ParamSlip), and 9 to Floweroff.exp3.json (ParamFlower). Despite the legacy filenames, these expressions overwrite their parameters with 1. The slide starts off. The controls remain independent, support the saved key assignments and do not suppress reply expressions. Clearing all expressions also removes accessories. The default-on policy applies on a new starter load.

SakuraAvatarViewport.cs supplies the starter flag to SakuraAvatarExpressions.cs. SakuraModelImport.cs assigns owned material variants by drawable ID after the optional desktop UV remap. It retains the existing 79 remapped meshes and graphics settings. The new portrait adds two sRGB mipmapped PNG resources under Assets/Resources/Sakura/SampleAvatar. PeachFace.bytes replaces the sampled skin and RoseIris.bytes replaces the sampled iris disc. Both are bound to _Portrait on dedicated materials and decoded once per mascot load. The original desktop 4096 base, 2048 detail, features.png and skin.png are reused. The small-device fallback still uses the bundled base texture.

## Rendering

Assets/Resources/Sakura/MascotFinish.shader is a local extension of the installed Cubism CompatibleBlend shader. It preserves source blend state and performs alpha-weighted colour reconstruction near edges before one premultiplication. The textile treatment darkens shadow values while preserving the lighter trim. Directional edge light and restrained sharpening come from four neighbouring samples. Hair and blossom low-alpha residue is attenuated. No global postprocessing or shared SDK materials were changed.

SakuraFaceAnchors.cs reads the current deformed vertex buffer. Iris pupil and shine positions follow each ring basis, with a local mask derived from WhiteL and WhiteR. ParamEyeLOpen, ParamEyeROpen and ParamEyeBallX/Y continue to drive the native geometry. The mask follows the eye whites and the material samples the new rose-coloured iris. The shader reinforces glints, pupil contrast and closed lid lines.

ParamMouthOpenY and ParamMouthForm continue to drive the original mouth forms. The closed lip has a gloss accent. A common antialiased mouth silhouette limits all six speaking strips. ParamMouthX provides sideways movement and ParamMouthFunnel selects the round shape.

The lens material removes local shear from the two lens grids and computes a separate specular contribution in lens coordinates. The two temples follow the outer hinges. Bangs_TempleL vertex 2 is the local reference for a shared correction of the blossom, chain and drop, retaining native pin-lag animation. Corrections are capped at 0.006 model units. There are no new native parameters, ArtMeshes, warp deformers or rotation deformers.

## ArtMesh material inventory

The names below come from the Unity renderer at runtime. WhiteL and WhiteR are read-only mask sources. The vertex pass tapers the lower cheeks and lifts the chin, adjusts brow, upper lash, nose and lip placement, and aligns the pupil, shine layers, lenses, temples and pin. The five eyewear meshes get LocalSortingOrder +17 to sit over the side fringe. The 12 material treatments plus the four face-specific treatments are listed below.

### 1 · Iris colour and pupil highlights (2)

`IrisR_Ring`, `IrisL_Ring`

### 2 · Pupil (2)

`IrisR_Pupil`, `IrisL_Pupil`

### 3 · Iris shine and lower light (4)

`IrisR_Light`, `IrisR_Catchlight`, `IrisL_Light`, `IrisL_Catchlight`

### 4 · Lashes and closed lids (4)

`S_EyeR_Upper`, `LidR`, `S_EyeL_Upper`, `LidL`

### 5 · Closed lip (1)

`MouthLip`

### 6 · Gold bridge and temples (3)

`Glasses_TempleR`, `Glasses_TempleL`, `Glasses_Bridge`

### 7 · Blossom and suspended details (3)

`Kanzashi_Blossom`, `Kanzashi_Chain`, `Kanzashi_Drop`

### 8 · Kimono and collar (37)

`Kimono_Neck`, `Kimono_ShoulderL`, `Kimono_ShoulderR`, `Kimono_BodiceR`, `Kimono_LapelR`, `Kimono_LapelL`, `Kimono_BodiceL`, `Kimono_ObiR`, `Kimono_Knot`, `Kimono_ObiL`, `Kimono_HipR`, `Kimono_HipL`, `Kimono_Tassels`, `Kimono_OuterFoldR`, `Kimono_CraneR`, `Kimono_CraneL`, `Kimono_OuterFoldL`, `Kimono_HemR`, `Kimono_HemL`, `Kimono_AnkleR`, `Kimono_AnkleL`, `Kimono_GetaR`, `Kimono_GetaL`, `KimonoR_Shoulder`, `KimonoR_Sleeve`, `KimonoR_Cuff`, `KimonoR_DrapeOuter`, `KimonoR_DrapeInner`, `KimonoR_TrainOuter`, `KimonoR_TrainInner`, `KimonoL_Shoulder`, `KimonoL_Sleeve`, `KimonoL_Cuff`, `KimonoL_DrapeInner`, `KimonoL_DrapeOuter`, `KimonoL_TrainInner`, `KimonoL_TrainOuter`

### 9 · Hair and bangs (102)

`Hair1_Root`, `Hair1_FallInnerR`, `Hair1_FallInnerL`, `Hair1_FallOuterL`, `Hair1_FallOuterR`, `Hair1_WaveOuterR`, `Hair1_WaveInnerR`, `Hair1_WaveInnerL`, `Hair1_WaveOuterL`, `Hair1_TipOuterR`, `Hair1_TipInnerR`, `Hair1_TipInnerL`, `Hair1_TipOuterL`, `Hair2_Root`, `Hair2_FallInnerR`, `Hair2_FallInnerL`, `Hair2_FallOuterR`, `Hair2_FallOuterL`, `Hair2_WaveOuterR`, `Hair2_WaveInnerR`, `Hair2_WaveInnerL`, `Hair2_WaveOuterL`, `Hair2_TipInnerR`, `Hair2_TipInnerL`, `Hair2_TipOuterL`, `Hair3_Bun`, `Hair3_TwistR`, `Hair3_TwistL`, `Hair3_CurlR`, `Hair3_CurlL`, `Hair4_Root`, `Hair4_FallOuterR`, `Hair4_FallInnerR`, `Hair4_FallInnerL`, `Hair4_FallOuterL`, `Hair4_WaveOuterR`, `Hair4_WaveInnerR`, `Hair4_WaveInnerL`, `Hair4_WaveOuterL`, `Hair4_TipOuterR`, `Hair4_TipInnerR`, `Hair4_TipInnerL`, `Hair4_TipOuterL`, `Hair6_Root`, `Hair6_FallOuterR`, `Hair6_FallInnerR`, `Hair6_FallInnerL`, `Hair6_FallOuterL`, `Hair6_WaveOuterR`, `Hair6_WaveInnerR`, `Hair6_WaveInnerL`, `Hair6_WaveOuterL`, `Hair6_TipOuterR`, `Hair6_TipInnerR`, `Hair6_TipInnerL`, `Hair6_TipOuterL`, `Hair8_Bun`, `Hair8_TwistR`, `Hair8_TwistL`, `Hair8_CurlR`, `Hair8_CurlL`, `Hair5_Root`, `Hair5_Braid1`, `Hair5_Braid2`, `Hair5_Braid3`, `Hair5_Ribbon`, `Hair7R_Root`, `Hair7R_FallOuterR`, `Hair7R_FallInnerR`, `Hair7R_FallInnerL`, `Hair7R_FallOuterL`, `Hair7R_WaveOuterR`, `Hair7R_WaveInnerR`, `Hair7R_WaveInnerL`, `Hair7R_WaveOuterL`, `Hair7R_TipOuterR`, `Hair7R_TipInnerR`, `Hair7R_TipInnerL`, `Hair7L_Root`, `Hair7L_FallOuterR`, `Hair7L_FallInnerR`, `Hair7L_FallInnerL`, `Hair7L_FallOuterL`, `Hair7L_WaveOuterR`, `Hair7L_WaveInnerR`, `Hair7L_WaveInnerL`, `Hair7L_WaveOuterL`, `Hair7L_TipOuterR`, `Hair7L_TipInnerR`, `Hair7L_TipInnerL`, `Hair7L_TipOuterL`, `Bangs_CrownR`, `Bangs_CrownL`, `Bangs_SweepR`, `Bangs_Fringe`, `Bangs_SweepL`, `Bangs_TempleR`, `Bangs_TempleL`, `Bangs_CurlR`, `Bangs_CurlL`, `Bangs_TipR`, `Bangs_TipL`

### 10 · Skin joins and fit layers (9)

`Body_Neck`, `Body_Collar`, `Body_UpperArmL`, `Body_UpperArmR`, `Fit_Kimono_Neck`, `Fit_Kimono_ShoulderL`, `Fit_Kimono_ShoulderR`, `Fit_Kimono_BodiceR`, `Fit_Kimono_BodiceL`

### 11 · Speaking mouth (6)

`MouthSmile_Teeth`, `MouthSmile_Cavity`, `MouthSmile_Tongue`, `MouthRound_Teeth`, `MouthRound_Cavity`, `MouthRound_Tongue`

### 12 · Lens and reflection (2)

`Glasses_LensR`, `Glasses_LensL`

### 13 · New face and jaw (1)

`Face_Skin`

### 14 · Lower lash mask (2)

`S_EyeR_Lower`, `S_EyeL_Lower`

### 15 · Brows (2)

`BrowR`, `BrowL`

### 16 · Nose (1)

`Face_Nose`


## Native authoring limits

The shader reflection is a separate mathematical layer within each lens draw. Independently editable lens highlights, separated lash strands, a true asymmetric lip deformer, fully overlapping tongue and teeth layers and new side-lock strands require PSD and Cubism authoring. Primary catchlights are part of the new iris and move with it. Secondary overlays keep the original rig’s weights. Runtime offsets do not change Cubism picking geometry. Low-alpha cleanup cannot recreate missing opaque pixels, close every painted cut or guarantee every possible motion and outfit combination. Recheck the UV constants, grid dimensions and hairpin anchor if the mascot is repacked or rerigged.
## Artwork provenance

The two new transparent PNG layers were generated with the built-in image tool using the supplied Gemini face rig sheet, then mapped in Unity. The original files are stored as .bytes for Unity TextAsset loading.

### PeachFace

Create one blank doll face base skin layer for an anime Live2D sprite from the supplied Sakura sheet. Only one floating bald face oval straight front view, smooth domed forehead, symmetrical gentle rounded cheeks, a finely tapered V jaw and small rounded point at chin, ultra clean thin rose-brown ink contour. Aspect width .82 times height. The ONLY artwork is the empty skin base shape. No hair, ears, neck, eyes, nose, lips, eyebrows, glasses, hat, accessories, lettering or other features at all, these are separate parts in the rig! The blank skin is warm luminous peach ivory with delicate subtle peach shading along the jaw and a soft warm rose blush in each cheek, centered 65 percent down. A few tiny fine coral hatching lines and white glints on each cheek. Match the master portrait's smooth warm cel shading finish. Transparent background. Shape fills the image entirely except a 4% clear margin.

### RoseIris

Using the attached Sakura face target, make a single Live2D texture layer: just ONE full circular anime iris isolated on transparency, no whites or eyelids, no lashes, no skin, no face, no writing, no graphic design. Match the exact eye colour and pupil proportions from the right-hand EYE RIG closeup on the supplied sheet. Deep reddish espresso burgundy dark upper gradient, rose and peach-pink lower half, shiny pale cream peach soft oval reflected pool of light at bottom center, dark wine thin limbal contour, tiny soft coral radial spokes, delicate darker crescent around pupil. One central dark reddish brown oval pupil, with burgundy edge, about 28 percent of iris width and 37 percent height. Bright sharp oval white catchlight at 10 o'clock and small white pin glint beside it, two little side glints. Clean painterly polished Japanese VTuber eye shading. Keep graphic and simple with no photographic fibers, no stars. Full uncut circle centered in square image, 5% empty transparent margin on all sides. Entire iris disk including its outline must be visible.
## Unity checks

MascotFinishCheck.Run in Assets/Sakura/Editor opens an empty scene for a dedicated batch test. It loads the built-in mascot, checks the shader, toggles all three imported bindings twice and checks their parameter values. It also checks that the default accessories permit the happy reply. The final Windows D3D11 Play Mode run passed. The test forces two updates for each static pose and warms the camera before capture. This is a snapshot check, not continuous tracking or a release build.

The test saved the 181 affected mesh names and remaining renderer assignments in finish-meshes.tsv. Portrait, smile, smirk, half, blink and round PNGs are under G:/AI assistant sakura/model-render-reports/SakuraFace. Pose order uses EyeOpen, MouthOpenY, MouthForm, AngleX and EyeBallX. EyeBallY follows at 40% of EyeBallX.

|Pose|Both eyes|Open|Form|Turn|Gaze X|
|---|---:|---:|---:|---:|---:|
|Smile|1|0|0.7|0|0|
|Smirk with MouthX 0.55|1|0|1|-16|-0.6|
|Half|0.5|0.55|0.5|22|0.7|
|Blink|0|1|0|0|0|
|Round with funnel 1|1|0.78|-0.65|-25|-0.9|

The new lower-lash arc replaces the old sampled skin matte. The gold hinge is composited over the outer temple rim. The crown and curl joins use small edge extensions and feathering. Faint horizontal joins remain visible at high magnification around the hair and collar. Side-lock clipping is still limited by the source cuts. The blush, jaw, hair and glasses placements are an interpretation of the master sheet.
