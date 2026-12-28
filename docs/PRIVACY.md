# MashiroCast privacy policy · 隐私政策

MashiroCast connects an Android phone or tablet to a Windows PC on a trusted local network or via USB. It has no service account, advertising SDK, cloud relay or developer analytics. The project does not operate a server that receives your screen, audio, files or clipboard.

## Local connections

While discovery is active the Android app sends local UDP probes. A responding PC advertises its device name and certificate fingerprint. Nearby network participants can observe discovery traffic and IP addresses. Pairing and reconnecting use device identifiers, credentials and settings. Use a network and devices you trust, verify the pairing code and keep listening ports off the public internet.

An active session transfers the selected screen and, depending on permission and audio settings, device playback audio. The receiving computer can see notifications and other visible content. Android system sharing requires system consent. ADB requires separate device authorization and grants broad debugging access. With ADB control enabled, requested input, copy, paste and file transfers may include private content. Files and copied items may remain on the receiving device or in its clipboard history. Stop sharing before opening sensitive content.

## Storage and choices

- Android keeps app settings and pairing records in app storage. Windows stores device identity, pairing state, settings and diagnostic files under `%LOCALAPPDATA%\MashiroCast`. Logs can include device or connection details. Review and redact them before sharing.
- Forget a device in the app to remove the app pairing. Revoke USB or wireless debugging authorizations separately in Android developer settings. Disable debugging when unused. Closing the Windows window leaves the receiver in the tray. Choose Exit from the tray to stop it.
- To reset data, clear app storage on Android and, after exiting, remove the Windows data directory. This resets the local identity and requires pairing again. Delete received files, clipboard history and any separate ADB keys or authorizations independently.

## Third parties

ADB, scrcpy, FFmpeg and SDL run locally. No SignPath service is called by the app at runtime. GitHub hosts the source, releases and issue tracker under the [GitHub Privacy Statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement). SignPath processes developer account and signing information under its [privacy policy](https://signpath.io/privacy-policy). Public issue reports are visible to others. Contact the [maintainer](https://github.com/Sheldon2233) for privacy questions.

## 中文摘要

设备发现会在局域网发送探测消息，电脑会返回设备名和证书指纹。请在可信网络使用，配对时核对两端验证码。投屏会传送屏幕内容，并根据授权和设置传送播放声音。开启 ADB 反控后，输入、复制粘贴和文件互传可能涉及私人信息。项目不提供云中转，不收集投屏内容或使用统计。

手机将配对和设置保存在应用内，电脑将身份、配对、设置和诊断日志保存在 `%LOCALAPPDATA%\MashiroCast`。提交问题前请清理日志中的私人信息。忘记设备不会撤销系统 ADB 授权。请在开发者选项中另行撤销。关闭窗口后电脑仍在托盘运行，右键退出才会停止接收。清除应用数据及电脑数据目录会重置配对，已接收的文件和剪贴板历史需单独清除。
