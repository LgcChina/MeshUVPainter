适用于 Unity 2022.3，支持简体中文、日文和英文。

### 3.5.0 更新

- **直接在模型上绘制**：2D / 3D 共用图层，支持画笔、橡皮、按 UV 边界填充和悬停高亮。Shift + 点击「3D」切换同屏。
- **可编辑的图片与文字投影**：移动、旋转、缩放浮图，可选曲面贴合、左右对称与 GPU 实时预览。确认后仍能编辑。
- **高清导出**：可按原素材重绘盖印与投影，单独输出透明 PNG。默认不覆盖文件，导出后自动定位。
- **工程保护**：自动保存与定时暂存分别计时，可恢复暂存、查看工程体积。提取打包图片不会覆盖已有文件。

**升级前请保存并备份工程。** 支持读取格式 1–10。含 3D 投影的工程无法用 3.2.0 打开，请另存副本。定时暂存只保留一份，不能替代正式保存。大范围贴合、急弯和褶皱位置可能缺边，建议确认后检查贴图。

### 安装

- **VCC / ALCOM**　添加或刷新 [LGC VRC Packages 合集](https://lgcchina.github.io/LGC-VRC-Packages/)，在项目中安装或更新「LGC网格UV绘画工具」。
- **手动安装**　将下方以 `com.lgcchina.mesh-uv-painter-` 开头的 ZIP 解压至 `Packages/com.lgcchina.mesh-uv-painter/`。升级前先保存工程，完整替换旧包。
- **打开工具**　等待 Unity 编译完成后，选择 **LGC → LGC网格UV绘画工具**。

[使用说明、协议与已知限制](https://github.com/LgcChina/MeshUVPainter/blob/3.5.0/Packages/com.lgcchina.mesh-uv-painter/README.md)
