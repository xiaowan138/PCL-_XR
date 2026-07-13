# XR875 启动器更新接口

把 `api/v1/launcher.json` 上传到 `xr875.scrbrbbs.com` 网站根目录对应位置，使下面地址能直接返回 JSON：

`https://xr875.scrbrbbs.com/api/v1/launcher.json`

当前启动器 EXE 放在 GitHub 仓库的 `XR-Release/`，因此 XR875 服务器只保存这个几百字节的 JSON，不保存 EXE、模组包或资源包。正式发布后也可改为 GitHub Release 地址。

发布新版时：

1. 在 GitHub 创建 `v*` 标签，工作流会生成并上传 `PCL2_XR-Starhub-Transit.exe`；也可以直接替换仓库 `XR-Release/` 中的 EXE。
2. 将 `version_code` 增大（必须大于启动器当前代码 409）。
3. 更新 `version`、`hash`、`size` 和 `changelog`，再上传 JSON。
4. `download_url` 可以继续使用 GitHub Release，也可换成其他直链。

模组和资源包仍由 `https://xr875.scrbrbbs.com/api/v1/manifest.json` 管理，两套接口互不影响。
