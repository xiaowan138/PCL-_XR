# XT586 启动器更新接口

将 `api/v1/launcher.json` 上传到新站 `xt586.scrbrbbs.com` 的网站根目录对应位置，使下列地址直接返回 JSON：

`https://xt586.scrbrbbs.com/api/v1/launcher.json`

启动器 EXE 放在 GitHub 仓库的 `XR-Release/`。因此 XT586 服务器只保存很小的 JSON，不保存 EXE、模组整包或资源包整包。

## 发布新版本

1. 构建后将 EXE 置于 `XR-Release/PCL2_XT星湾交通.exe`；也可创建 `v*` 标签，GitHub Actions 会打包同名文件。
2. 计算 EXE 的 SHA-256 与字节大小。
3. 将 `version_code` 增大到高于启动器内置代码（当前为 `413`），然后更新 `version`、`download_url`、`hash`、`size` 与 `changelog`。
4. 把 JSON 同时上传至新站 `xt586.scrbrbbs.com/api/v1/launcher.json`。

## 从 XR875 迁移

旧版启动器仍会访问 `https://xr875.scrbrbbs.com/api/v1/launcher.json`。在旧域名保留该 JSON，并让它指向同一份 `PCL2_XT-Bay-Transit.exe`，直到绝大多数玩家完成一次更新。这样旧启动器会自动迁移到新的 XT586 更新域名。

模组与资源包清单由 `https://xt586.scrbrbbs.com/api/v1/manifest.json` 管理。新启动器只访问这个新地址。
