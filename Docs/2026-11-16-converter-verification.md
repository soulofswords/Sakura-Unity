# VRM / PMX conversion verification — 2026-11-16

## Verified defect and changes

The existing external installation at `C:\AI\Model-To-PMX` reports required HEAD
`5b00e66ac5585e0c6402ea30ccab5c05fad6db2e`, but has modified tracked conversion
scripts. The original bridge accepted these scripts based only on HEAD. Actual
VRM-to-PMX conversion failed with `IndexError: list index out of range` in
`formats/pmxio.py:501`, called by the modified `convert/vrm2pmx.py:990`.

The bridge now rejects tracked changes under `convert/` and `formats/` before
launching the external converter. A regression test creates a real Git fixture,
accepts its clean pinned revision, modifies its script, and requires rejection.
The test failed before the fix and passes after it.

The converter panel now retains the specific bridge error after process exit;
previously its completion handler overwrote that diagnosis with a generic error.
Exit 130 also retains a cancellation-specific status.

The external installation and original models were preserved. A clean local
clone of its existing Git object data, with no network download or dependency
installation, is available for use in the converter folder field:

`C:\AI\Unity-Verification\converter-2026-11-16\Model-To-PMX-pinned`

## Actual conversion runs

Runtime: `C:\AI\unity exe\Sakura Companion\Sakura\venv\Scripts\python.exe`
(Python 3.12.10). Models and their texture folder were copied from the packaged
library's `models\pmx\AI_Assistant_PMX_Models\Irina` directory to the independent
verification root's `models\Irida` directory. Source copies match the original
SHA-256 hashes, recorded in `output-structure.json`.

From the Unity repository, both final commands returned exit 0:

```powershell
$root = 'C:\AI\Unity-Verification\converter-2026-11-16'
$py = 'C:\AI\unity exe\Sakura Companion\Sakura\venv\Scripts\python.exe'
& $py Tools/vrm_pmx_convert.py --input "$root\models\Irida\source.vrm" --model-root $root --converter-root "$root\Model-To-PMX-pinned" --python $py --output-name Irida_to_PMX_final --job-id 12345678-1234-1234-1234-123456789a05
& $py Tools/vrm_pmx_convert.py --input "$root\models\Irida\source.pmx" --model-root $root --converter-root "$root\Model-To-PMX-pinned" --python $py --output-name Irida_to_VRM_final --job-id 12345678-1234-1234-1234-123456789a06
```

Output names are intentionally unique and cannot be rerun unchanged over existing
outputs. Logs: `vrm-to-pmx-final.log`, `pmx-to-vrm-final.log`. The unchanged dirty
installation is now rejected with a clear modified-files error, logged in
`dirty-rejected.log`.

| Output | Verified structure |
| --- | --- |
| `models\converted\Irida_to_PMX_final\Irida_to_PMX_final.pmx` | 34,719 vertices; 42,097 triangles; 148 bones; 15 materials; 16 morphs; all 5 referenced textures exist and are nonempty; parser consumes the complete file; valid face indices and finite positions |
| `models\converted\Irida_to_VRM_final\Irida_to_VRM_final.vrm` | VRM 1.0; 150 nodes; 12 primitives; 16 morph targets; 21 humanoid mappings including all required bones; all 6 embedded images have valid buffer ranges and PNG headers/dimensions |

Independent structural inspection is reproducible using
`& $py "$root\inspect_outputs.py"`. It writes `output-structure.json`.

## Tests and limits

`& $py -m unittest Tools.test_vrm_pmx_convert -v`: 7 passed.

`& $py -m unittest discover -s Tools -p 'test_*.py' -v`: 52 tests run,
OK, 1 skipped (`test_manifest_never_follows_symlink`: symlinks unavailable).
Full output: `python-tools-tests.log` in the verification root.

These are conversion and structural checks, not proof of Unity importer or
visual fidelity. Main-session Unity import checks remain separate. The converted
PMX contains zero rigid bodies/joints; the converted VRM has no
`VRMC_springBone` extension. Physics therefore needs target-format setup. Facial
presets, axis/scale correctness in animation, alpha/toon/MToon appearance,
accessory visibility, extreme poses and full round-trip fidelity require review.
The patched bridge differs from the existing packaged copy until the main build
and packaging step updates it.
