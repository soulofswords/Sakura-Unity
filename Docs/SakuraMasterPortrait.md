# Sakura master portrait in Unity

This revision applies only to the built-in starter avatar. It takes precedence over the face treatment in SakuraMascotFinish.md. The supplied 2688 × 1512 PNG is stored as MasterSheet.bytes in Assets/Resources/Sakura/SampleAvatar. It contains no lower body. Below the shoulder overlap the existing Sakura kimono, hands, obi and skirt remain animated by Cubism.

## What actually moves

SakuraModelImport.cs loads the sheet. SakuraMasterPortrait.cs removes connected background paper in memory and updates material uniforms after expression evaluation in SakuraAvatarExpressions.cs. SakuraAvatarViewport.cs identifies starter loads. Digit 7 toggles ParamGlasses, 8 toggles ParamSlip, 9 toggles ParamFlower. Glasses and flowers start visible. No serialized prefab or SDK files changed.

MascotFinish.shader includes MasterPortrait.hlsl. Face_Skin supplies the existing grid. Its vertex shader maps the sheet onto head and shoulder coordinates. Its fragment shader samples the original portrait and blends the lower edge into the native costume. The returned color is premultiplied once. WhiteL and WhiteR get dedicated materials for suppression. The mesh manifest in the render folder lists every drawable and material. On the master path the other finish materials are suppressed except styles 8 and 10, wave pieces and hair tips. Hair1_Wave pieces fade at their upper edge. See SakuraMascotFinish.md for the native texture treatment and fallback rig.

* ParamAngleX/Y/Z, ParamBodyAngleX/Z, ParamBreath and ParamBustX/Y drive the head and torso transition. ParamCompact, ParamChibi and ParamOutfit change registration or cut length. ParamFullBust is read but has no independent portrait displacement.
* ParamEyeROpen and ParamEyeLOpen blend the supplied half and closed lid examples. ParamEyeBallX/Y shift the open pupil and shine together. Half gaze is horizontal only. ParamBrowRY/LY, ParamHairSwing, ParamFringe and ParamPinLag offset local regions.
* ParamMouthOpenY scales the speaking example within a soft boundary. ParamMouthForm changes speaking width, ParamMouthX selects a side for the smirk and ParamMouthFunnel narrows speech. Teeth, gloss and tongue are painted together.
* ParamFlower off uses mirrored hair. ParamGlasses off reconstructs covered skin and eye areas from the example. ParamSlip down uses a procedural gold rim. These reconstructions are estimates. There is no separate reflection layer.
* ParamHair, ParamEyeStyle or ParamLipStyle at 0.5 or above restores the native face and alternate art. This switch can visibly change the face.

## Authoring work still required

The default portrait is a shader composite. No new Cubism ArtMeshes, deformers, keyforms, native clipping IDs, PSD layers or atlas entries were authored. A fully independent rig needs clean artwork beneath glasses, temples, flowers and fringe, separate lenses and highlights, eye-white masks, iris parts, lip edges, cavity, teeth and tongue. The artist must extend the side locks behind the shoulders, key turn and blink poses and export a new MOC3. The flattened sheet cannot establish hidden surfaces or an exact full-body match.

## Verification

Unity batch Play Mode captures are in ../model-render-reports/SakuraMaster relative to the project root. The registered capture is aligned to the neutral sheet. finish-pixels.json gives source rectangles in x, y, width, height order, mean absolute RGB error on a 0–255 scale, fraction of pixels within three levels in every channel and maximum channel error. These measurements cover selected neutral areas only. The check does not test a standalone build, physical input, all combinations of outfits, or live motion. The Windows icon restoration error in the Editor shutdown log is separate from the render check.

The render folder also contains master-drawables.csv for the 183 finish assignments and finish-meshes.tsv for all 1,029 drawables. SakuraStudio.cs guards the Windows-only NudgeOutsidePhysics call with the same platform condition as its declaration to allow Editor compilation.
