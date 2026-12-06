# Sakura Mobile on iPhone

## Apple device targets

- **MacBook Air and MacBook Pro with M1 or newer**. The preview includes an
  Apple silicon executable and targets macOS 12 or newer. The backend's
  guided local Ollama setup requires macOS 14 or newer.
- **iPhone X and newer** on iOS 15 or newer. Install iOS 16 or newer for the
  current TestFlight app. Face tracking is enabled only when ARKit reports
  that it is supported on the device.
- **iPad Pro models with Face ID and a front TrueDepth camera** on iPadOS 15 or
  newer. The iPad uses the same mobile build. TrueDepth tracking uses the
  front camera and its depth sensor. Other supported iPads may provide
  camera-based tracking through ARKit.

Verify the iPhone X on iOS 16, a newer iPhone, a TrueDepth iPad Pro, and an
M1 Mac before marking these device groups as tested.

## Build from Windows

Run **Build Apple MMD plugins** in GitHub Actions and extract its
`mmd-apple-plugins` artifact into
`Packages/com.yohawing.mmd-loader/Runtime/Plugins`, preserving the `iOS` and
`macOS` folders. The native macOS job builds both plugins with Bullet physics.
The local iPhone and Mac import previews use the same PMX parser built without
Bullet physics. Test PMX hair and cloth physics with the hosted Mac build.

Run Unity in batch mode with iOS Build Support, `-buildTarget iOS`, and
`-executeMethod Sakura.Unity.Editor.SakuraBuild.ExportIos`. Set
`SAKURA_BUILD_OUTPUT` to the output directory. With Pillow installed, run
`python Tools/prepare_ios_export.py "<output>/iOS/Sakura Mobile"` to add the
App Store icon. Archive the contents of
`iOS/Sakura Mobile` at the ZIP root so `Unity-iPhone.xcodeproj` and
`Libraries` sit beside each other.

Store the trusted ZIP at a private HTTPS download URL. In the Sakura Unity
repository, set the Actions secret `IOS_EXPORT_URL` to that URL. In **Actions →
Sakura iOS build**, enter the SHA-256 of the ZIP and run with
**Sign and upload to App Store Connect** unchecked. This compiles the iPhone/iPad app and publishes a workflow artifact
containing `Sakura-Mobile-iOS-Unsigned.ipa`. Extract the IPA from the artifact
ZIP. On a Windows PC or Mac, set up [AltStore Classic](https://faq.altstore.io/altstore-classic),
then open **AltStore → My Apps → +** on the iPhone or iPad and select the IPA.
AltStore signs it for your device. Free Apple Account signing expires after
seven days, so refresh through AltStore before it expires. On Windows, use
`Get-FileHash -Algorithm SHA256 -LiteralPath <zip>` to get the hash.

For TestFlight, register `app.sakura.mobile` in App Store Connect. Add the
repository variable `IOS_TEAM_ID` and these Actions secrets before rerunning
with upload enabled.

| Secret | Value |
| --- | --- |
| `IOS_SIGNING_P12` | Base64 of the Apple Distribution certificate and private key in a PKCS#12 file |
| `IOS_SIGNING_PASSWORD` | PKCS#12 password |
| `IOS_PROVISIONING_PROFILE` | Base64 of the App Store Connect profile for `app.sakura.mobile` |
| `ASC_KEY_ID` | App Store Connect API key ID |
| `ASC_ISSUER_ID` | App Store Connect team API issuer ID |
| `ASC_PRIVATE_KEY` | Contents of the App Store Connect team API key `.p8` file |

Once App Store Connect processes the build, add it to the tester group. Open
the invitation in TestFlight on the iPhone.

## Pair to a desktop

Android and iPhone use the same **Connect to Windows or Mac** flow. On the
desktop, open **Sakura Mobile → Enable phone connection → New device**. On
the same private network, enter the shown HTTPS address, certificate
fingerprint, and pairing code. Both phones can remember multiple desktop
addresses, including multiple hosts running Companion or VTuber.

The macOS player needs a separate Sakura backend folder containing `app.py`.
On an Apple silicon Mac, the backend's existing `setup-macos.command` prepares
its `.venv-macos` environment. The Unity player reads `SAKURA_MAC_BACKEND` or
uses the `Sakura` directory in its Unity persistent data folder. A native
`venv/bin/python3` environment is also accepted. The Mac-hosted relay still
needs verification on macOS.

## Device checks

- In mobile VTuber mode, load a Live2D or VRM avatar and start face tracking.
  Allow camera access and face forward to calibrate. Check head rotation, each
  eye independently, mouth opening, smile, and recovery after looking away.
- Confirm that switching modes or backgrounding the app stops the camera.
- Import a VRM and a packaged PMX or Live2D model from Files. In Companion,
  allow microphone and speech-recognition access, then try Mic, Dictate,
  and a spoken reply.
- Verify Companion chat history and audio, then VTuber expressions, over
  Android → Windows, iPhone → Windows, Android → macOS, and iPhone → macOS.
  Reopen each phone app and reconnect to both desktop hosts.
