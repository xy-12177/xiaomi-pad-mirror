# 第三方组件声明

本仓库的原创代码以 [MIT](LICENSE) 许可证发布。仓库中附带的第三方组件遵循各自原有的许可证。

## ScreenStream

- 版本：4.5.4（F-Droid 构建）
- 作者：Dmytro Kryvoruchko
- 许可证：MIT（全文见 [licenses/ScreenStream-LICENSE.txt](licenses/ScreenStream-LICENSE.txt)）
- 上游仓库：<https://github.com/dkrivoruchko/ScreenStream>
- F-Droid 页面：<https://f-droid.org/packages/info.dvkr.screenstream/>
- 仓库内文件：`ScreenStream-4.5.4.apk`，按原样分发，未作修改
- SHA-256：`5E3CFC9D5AD3CB5A01C3F3C86D08BFEEED64258763EB1FDA5FF50F24FB63C1A3`

程序的「传输安装包」功能只提供该 APK，并在启动前校验上面的 SHA-256。

## scrcpy

- 许可证：Apache-2.0
- 上游仓库：<https://github.com/Genymobile/scrcpy>
- 本仓库不分发 scrcpy。程序会调用用户通过 Winget 或官方 Releases 安装的 scrcpy。

## adb（Android Platform Tools）

- 许可证：Apache-2.0（随 Android SDK Platform-Tools 附带）
- 本仓库不分发 adb。使用 USB 模式时，由 scrcpy 发布包或 Android SDK 提供。
