# Third-party notices

## .NET Standard compatibility assemblies

These assemblies are included under `Assets/Plugins` for `Sakura.Runtime` CP932/Shift-JIS decoding and encoding. Versions are pinned from NuGet package contents; they are not copied from the .NET Framework reference assemblies. Each package is MIT-licensed by Microsoft/dotnet foundation. Package metadata and license text are available from the linked NuGet pages.

| Assembly | NuGet package | Version | License | SHA-256 |
|---|---|---:|---|---|
| `System.Text.Encoding.CodePages.dll` | [System.Text.Encoding.CodePages](https://www.nuget.org/packages/System.Text.Encoding.CodePages/6.0.0) | 6.0.0 | MIT | `B6EFA7B8399200093D4DE8C66D186B0DFA222632317EC839E96B541188866D03` |
| `System.Memory.dll` | [System.Memory](https://www.nuget.org/packages/System.Memory/4.5.4) | 4.5.4 | MIT | `D2E3949FCF3A3B3A20BB9A568A4DA582D9A90D64F34C0BDC07C9029BFE8F1858` |
| `System.Buffers.dll` | [System.Buffers](https://www.nuget.org/packages/System.Buffers/4.5.1) | 4.5.1 | MIT | `C65FFF603B283DC966D1A8B730C11D5E5E750E8021BD24640612F6CC3F2C6FB7` |
| `System.Numerics.Vectors.dll` | [System.Numerics.Vectors](https://www.nuget.org/packages/System.Numerics.Vectors/4.4.0) | 4.4.0 | MIT | `2324EE5A35674269225E2AA20957CE8830DBCA0CFFB918BD593F7A3222DEE480` |
| `System.Runtime.CompilerServices.Unsafe.dll` | [System.Runtime.CompilerServices.Unsafe](https://www.nuget.org/packages/System.Runtime.CompilerServices.Unsafe/6.0.0) | 6.0.0 | MIT | `01748200F2400C742AA689F1F5101BD6298EFDFD92C00C18F4FA473847235BA9` |

These support the `shift-jis-encoding` parity check. They do not change imported model data or the source PMX/VRM/Live2D files.

## Embedded packages and renderers

Everything under `Packages/` and `Assets/Live2D/` is third-party code with its own terms. The top-level GPL applies to Sakura's original source, not to these components, and does not grant rights to redistribute them on its own conditions.

| Component | Location | Terms |
|---|---|---|
| UniVRM (`com.vrmc.vrm`, `com.vrmc.gltf`) | `Packages/com.vrmc.vrm`, `Packages/com.vrmc.gltf` | MIT. © 2020 VRM Consortium, © 2018 Masataka SUMI (MToon), © 2018 ousttrue. See `LICENSE.txt` and `LICENSE.md` in each package. |
| MMD Loader (`com.yohawing.mmd-loader`) | `Packages/com.yohawing.mmd-loader` | MIT, © 2026 yohawing (`LICENSE`). The native `mmd_runtime_ffi` builds for Windows, Android, iOS and macOS ship under the same terms. |
| WebView Toolkit (`com.webviewtoolkit.core`) | `Packages/com.webviewtoolkit.core` | MIT, © 2026 WebView Toolkit (`LICENSE`). |
| Live2D Cubism SDK for Unity | `Assets/Live2D/Cubism` | Proprietary, not GPL. `LICENSE.md` and `NOTICE.md` / `NOTICE.ja.md` in that folder, plus the [Live2D proprietary software licence agreement](https://www.live2d.com/eula/live2d-proprietary-software-license-agreement_en.html) and [SDK publication terms](https://www.live2d.com/en/sdk/license/). Combining it with Sakura source is covered by the optional permission in `LICENSE-EXCEPTIONS.md`. |
| Bundled sample avatar | `Assets/Resources/Sakura/SampleAvatar` | The Sakura mascot, authored for this project; no third-party terms. |
| Unity packages | `Packages/manifest.json` | Each `com.unity.*` package is used under Unity's own terms. |

Imported PMX, PMD, VRM and Live2D characters, their textures, motions and voices are not part of this repository and are not covered by its licence. Obtain the creator's or publisher's permission before sharing any model you import.
