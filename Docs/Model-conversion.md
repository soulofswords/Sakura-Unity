# PMX and VRM conversion

Open **Models → Converter**, select the source and enter a new output name. Leave **Appearance only** off for a rigged model. Turn it on only if you want a neutral placeholder rig with no source physics.

Install the optional [Model-To-PMX engine](https://github.com/SaraKale/Model-To-PMX) separately. Use an empty destination and select the resulting folder in the converter.

```powershell
git clone https://github.com/SaraKale/Model-To-PMX.git Model-To-PMX-pinned
git -C Model-To-PMX-pinned checkout 5b00e66ac5585e0c6402ea30ccab5c05fad6db2e
```

Git must be installed. Sakura checks the revision and rejects modified tracked files in the engine's convert and formats directories. The GPL-3.0 engine runs separately under Sakura's Python. It is not bundled.

Output goes to a new folder under `models/converted`. Keep the entire folder together, especially PMX texture files. Existing output names are refused. Cancel stops the child process and discards the private staging folder.

## What to inspect

- Open `mapping-report.json` to review the transfer counts, limitations and engine log. A completed conversion means the file was written. Test the model in your target app before sharing.
- In VRM, check the resting pose, bends, eyes, mouth, hair and clothing. The converter keeps up to four skin weights per vertex. SDEF and QDEF become linear skinning. Material seams can split vertices without changing the triangles.
- In PMX, check expression sliders, gravity and collisions. The converter approximates springs with anchored rigid bodies and joints. VRM 0.x and 1.0 use different spring definitions. In the reverse direction dynamic PMX chains become VRM springs. Joint limits, IK, cloth constraints and collision shapes have no exact equivalent.
- Check transparency, outlines and lighting. Base maps are assigned where supported. Other embedded VRM images are retained beside the PMX. The image list in `conversion-stats.json` and `vrm-settings.json` preserve references for manual shader work. PMX auxiliary maps are saved alongside the VRM where supported. Original PMX rig and material settings are recorded under `extras.sakuraPMX` in the GLB. External apps can ignore these records. On a return conversion Sakura checks the rig signature and rest pose before restoring original PMX bone order, IK, rigid bodies and joints. Edited or stripped rigs use the approximate spring conversion instead. Check the restored_native_rig field in the report.
- Keep your originals. Editing and converting back can change the model. Review original credits and usage permissions before sharing.

## Unity import check

Set `SAKURA_CONVERSION_CHECK` to absolute output model paths separated by the OS path separator. Run the editor with `-batchmode -projectPath <project> -executeMethod Sakura.Unity.Editor.SakuraConversionChecks.RunBatch -logFile <log>`. The method exits after checking skinned meshes, bone references and VRM humanoid validity.

## Check an entire library

Run these from the Unity project folder using Python 3.11 or newer. The scanner uses the adjacent Sakura backend for model validation. Supply `--backend` for a different location. Pillow is needed for texture repairs.

```powershell
python Tools/scan_model_folders.py "G:\vtuber\3d" "G:\vtuber\live2d" "..\Sakura\models" --report library.csv
python Tools/scan_software.py --staging "../Sakura-3.0/windows-staging"
python -X utf8 Tools/verify_all.py
```

The library check walks subfolders, skips links and Mac archive metadata, and reads PMX material references, bone parents, VRM humanoid metadata and Live2D manifest dependencies. It does not render each model. Use a new report name on each run. A review can mean a stage, prop, custom rig, or optional shading map. A fix indicates a failed check such as a missing base texture.

For a repair pass, add `--repair` to the library command. It can create a missing `textures.json` for a unique, decodable local texture match and copy missing expression files from the model's own `expressions` directory. It leaves existing maps, manifests, model files and images untouched. An old user mapping can still require manual changes. PMX hierarchy cycles and invalid parents are repaired in memory during rigged conversion. The conversion report lists the affected bone indices.

The software check inventories Git files, checks Python syntax, JSON parsing, Unity metadata and unresolved merge markers, and compares installed top-level Python modules with the source when staging is supplied. The metadata templates under Tools are inputs to the build scripts and are excluded from Unity GUID checks. Run the test suite separately to exercise behavior.
