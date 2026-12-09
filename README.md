# iOS UIScene Lifecycle Backport

为 Unity **2021.3.45f2、2022.3.62f2 和 2022.3.62f3** 导出的 iOS/iPadOS 单主窗口应用回移植 UIScene 生命周期，并保留 URL Scheme 和 Universal Link 的冷启动与运行中转发。

## 安装

1. 安装目标编辑器的 iOS Build Support，并将构建目标切换到 iOS。
2. 在 **Window → Package Manager → + → Add package from git URL** 中输入仓库的 HTTPS 克隆地址（以 `.git` 结尾）。本地安装可用 **Add package from disk** 选择仓库根目录的 `package.json`。[Unity Git 安装说明](https://docs.unity3d.com/2021.3/Documentation/Manual/upm-ui-giturl.html)
3. 在 Player Settings 中将最低 iOS 版本设为 **13.0 或更高**。使用 Xcode 27 时设为 **15.0 或更高**。[Apple Xcode 系统要求](https://developer.apple.com/xcode/system-requirements/)
