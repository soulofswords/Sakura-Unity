# Get started with Sakura

On Windows, use **Help** in the title bar to open the setup guide. The guide opens the matching panels as you go. You can skip it and reopen it at any time in Companion or VTuber mode.

## Choose an installer

| I want to… | Install |
| --- | --- |
| Chat with a character or use Sakura Agent | **Sakura Companion** for Windows |
| Animate an avatar and send it to OBS | **Sakura VTuber** for Windows |
| Use Sakura on a phone or link my phone to my PC | **Sakura Mobile** for Android |

[Download Sakura](https://github.com/soulofswords/Sakura-Downloads/releases/latest)

## Start a conversation on Windows

1. Open **Sakura Companion**. Choose **Chat with AI on this PC** to use an installed local model or download one. Choose **Chat with cloud AI** if you already have an API key from an AI provider. To start with your camera and avatar, choose **Use my avatar for streaming**.
2. Open **Models**. Choose a character from your library or use **Upload VRM**, **Upload PMX**, or **Upload Live2D**.
3. In **Chat with Sakura**, type `Hello` and press **Enter**. If the app is in its small desktop window, click **Chat** first.
4. To speak, open **Voice & speech** and choose **Preview voice**. Then turn on the microphone when you want to talk.

If Sakura cannot reply, open **Settings → AI & LLM**. For local AI, select **Find installed local models** and choose an available model. For cloud AI, check your provider, API key and model. Select **Save settings**, then **Test saved AI connection**. A local model can take longer to reply the first time it loads.

For gaming, open **Commands → Game companion settings** to choose your regular chat model and an optional game model. Game screen understanding requires a vision-capable model and screen capture you turn on yourself.

### Walk around the desktop

With a rigged PMX or VRM character loaded and camera tracking off, open **Commands → Go outside settings** to set the desktop **Size**, choose whether Sakura roams and uses window edges, and pick a starting activity. Then choose **Go outside**. Tap the character to wake her or get a reaction. Hold **Shift** and drag to move her. Right-click her to return to Companion and adjust the desktop size again.

## Set up your avatar for streaming

1. Open **Sakura VTuber** and choose a character in **Models**.
2. In **Camera & tracking**, select your webcam and click **Start tracking**. Look straight ahead, then click **Calibrate neutral face**. Enable hand tracking if you want to use it.
3. Go to **Streaming & output → Output health**. Choose **Record 5-second local test**, then **Open captures folder** to check that the avatar appears and moves as expected.
4. For OBS, start **Spout 2** or **Virtual Camera** in **Streaming & output**. For Virtual Camera, select Sakura’s camera in an OBS **Video Capture Device** source. Spout requires an OBS source that can receive Spout.

### Add your own character

- **VRM:** Choose the `.vrm` file.
- **PMX:** Keep the model and its texture files together. Select the `.pmx` inside the complete model folder.
- **Live2D:** Keep the `.model3.json`, textures, and associated files together. Select the `.model3.json` in the complete model folder.

Search by model name or folder in the character picker. Use **Previous** and **Next** to browse large result sets. When a PMX includes author notes, you can reopen them under **Models → Framing & customization → Model comments**.

Use **Cloud import PMX**, **Cloud import VRM**, or **Cloud import Live2D** to browse Sakura’s own catalog after signing in. To troubleshoot a character, open **Models → Model health & repair**. For PMX, **Repair missing texture paths** fixes references when Sakura can uniquely match a file in the model package. For PMX or VRM physics, **Check & repair for eight seconds** fixes measured unstable bones in the loaded character. If artwork is missing or the rig was authored incorrectly, the model package may still need editing.

## Work with Sakura Agent and the AI cohost

- In Companion’s **Agent mode**, choose a workspace in **Task settings** and start a task. When the parent task is ready, open **Delegate to subagents** and enter two to four independent tasks, one per line. Review the delegation, then open a worker’s task from **Activity & results** to see its results and pending approvals.
- For a public page that needs JavaScript, ask Agent to **read this page with Obscura** and include the URL. On Windows, extract the standard Obscura v0.2.8 archive into `%LOCALAPPDATA%\Sakura\tools\obscura-0.2.8` with the executable and its DLLs together. You can also set `SAKURA_OBSCURA_PATH` to the absolute path of a trusted Obscura executable before starting Sakura. [Obscura releases](https://github.com/h4ckf0r0day/obscura/releases/tag/v0.2.8)
- **Commands → Help me with this screen** drafts a Computer Use task. Describe the problem, choose a workspace, start the task, and review the proposed action before Sakura interacts. **Diagnose Sakura** drafts an app diagnostics task that asks for a repair proposal and verification.
- **Commands → AI VTuber cohost** opens the chat cohost in Companion. Connect a supported livestream chat and enable **Review comments before Sakura speaks** if you want to approve messages first. The standalone VTuber edition has a Chat Reader in **Streaming & output**.

## Connect Sakura Mobile

- **Use on this phone** opens Companion on Android. Choose a supported AI provider, enter its key, and use **Find models** to select an available model.
- **VTuber** opens the phone’s avatar and tracking mode.
- **Connect to PC** pairs the phone with your desktop. Put both devices on the same Wi-Fi network. On Windows, open **Sakura Mobile** from the left toolbar, enable the phone connection, and create a pairing code. On the phone, choose the PC and enter the code. Compare the certificate fingerprint during pairing.

On Windows, **Control PC desktop** in paired phone chat shows the primary screen and sends touch, mouse, and keyboard input after someone approves on the PC. Select **Stop phone control** in Sakura’s Windows title bar to end the session. To queue an Agent task, send **agent: [goal]** from paired Companion chat. Open the task in the PC Agent panel to plan and approve workspace file steps.

To use your phone as a Companion camera, pair it with Sakura Companion and tap **Share phone camera** in **Connect to PC**. Open **Camera & tracking → See objects** on the PC to see the view. On your phone, enter a question and tap **Ask about this view**. Your PC sends the selected image to its configured vision model. Turn on **Include camera in chat** to use a fresh image with ordinary messages and keep context across follow-up questions. Camera sharing and visual context clear when you leave the app.

In Companion on Windows or in its paired phone chat, try **Open a game for me**. Sakura lists installed Steam and Epic titles. Reply with a title or say **Play [game]**. For **Shut down my PC**, approve the prompt on Windows. Save your work first. Windows starts a 30-second countdown after approval.

To let a desktop send tracking commands to a phone, pair it first. Open **VTuber** on the phone and turn on **Share tracking with the paired PC**. Keep the app open and allow camera access. On the desktop, choose **Phone** as the source in **Camera & tracking**, then start tracking on either device. Phone tracking sends head pose. Supported iPhones also send blink, mouth, and smile signals.

## Translate comics

In Companion chat, click **Translate → Translate screen to English**. Keep the comic on your primary display and place Sakura beside it so the dialogue stays visible. Sakura sends the visible frame to your selected vision model and shows English in the panel. Scroll normally and pause briefly when you want the next translation. Use **Stop translation** when you finish.

## Find a control quickly

| I want to… | Where to look |
| --- | --- |
| Find a Windows panel by name | **Commands** or **Ctrl+K** |
| Show just the Companion character on my desktop | **Ctrl+Shift+T** toggles the transparent window |
| Switch to work tools and reusable skills | **Agent mode** in Companion |
| Find camera or sound settings | **Camera & tracking** or **Voice & speech** |
| Reopen setup | **Help** in the Windows title bar |
