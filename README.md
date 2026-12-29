# Siemens.Tia.McpServer

面向 **Siemens TIA Portal（V20 ~ V16）Openness** 的独立 64 位 `stdio` **Model Context Protocol (MCP)** 服务端。  
可直接接入 **KAgent**、**Claude Desktop**、**Cursor**、**VS Code / Cline** 等任意支持 MCP 协议的 AI Agent 客户端，让大模型安全地查询设备、读写 **SCL 纯源码** 与 **SIMATIC SD（`.s7dcl`）LAD 梯形图**、编译诊断并保存项目。

## 核心特性

- **零编译期 Openness 硬依赖**：运行时通过环境变量 `TIA_OPENNESS_DLL`、64 位注册表与常见安装目录自动探测加载 `Siemens.Engineering.dll`（优先 V20，向下兼容 V19/V18/V17/V16）。
- **64 位 + 单线程 STA 调度**：内置专用 `StaDispatcher`，满足 TIA Portal Openness COM/STA 线程要求。
- **双通道文本化读写（告别手拼冗长 XML）**：
  - **LAD / FBD 图形块**：支持 TIA Portal V20 **SIMATIC SD（`.s7dcl` / `.s7res`）** 文本格式导入导出（`ExportAsDocuments` / `ImportFromDocuments`）。
  - **SCL / DB 代码块**：支持外部源纯 `.scl` 文本导出与直接生成块（`GenerateSource` / `CreateFromFile` + `GenerateBlocksFromSource`）。
  - **传统 SimaticML XML**：继续保留作为通用兜底格式。
- **独立免安装**：单目录绿色运行，支持通过 GitHub Releases 独立通道热更新。

## 内置 16 个 MCP 工具

| 工具名 | 分类 | 说明 |
| :--- | :--- | :--- |
| `tia_ping` | 状态诊断 | 检查 64 位进程、STA 线程、Openness DLL 探测结果与当前连接项目 |
| `tia_list_instances` | 实例管理 | 列出本机正在运行的 TIA Portal 进程（PID、界面模式、项目路径） |
| `tia_connect` | 实例管理 | 附加到运行中的 TIA 实例，或按路径打开 `.ap20`/`.apXX` 项目 |
| `tia_list_devices` | 项目浏览 | 列出设备、站点与 PLC 软件容器 |
| `tia_list_blocks` | 项目浏览 | 递归列出全部 `OB / FB / FC / DB`（含分组、编号、语言、一致性） |
| `tia_export_block_sd` | SIMATIC SD (LAD/FBD) | 导出程序块为 TIA V20 `.s7dcl` + `.s7res` 可读文本 |
| `tia_import_block_sd` | SIMATIC SD (LAD/FBD) | 从 `.s7dcl` 文件或直接传 `s7dcl_code` 文本导入/覆盖程序块 |
| `tia_export_scl_source` | SCL 纯源码 | 将 SCL / DB 块直接导出为纯 `.scl` 文本源码 |
| `tia_import_scl_source` | SCL 纯源码 | 从 `.scl` 文件或直接传 `scl_code` 文本生成/覆盖 PLC 块并自动清理临时源 |
| `tia_export_block` | SimaticML XML | 导出传统 Openness XML（兜底格式） |
| `tia_import_block` | SimaticML XML | 从传统 Openness XML 导入/覆盖块（兜底格式） |
| `tia_create_block_group` | 块管理 | 递归创建程序块分组文件夹（如 `Drives/Motors`） |
| `tia_delete_block` | 块管理 | 按名称删除指定程序块 |
| `tia_compile_plc` | 编译诊断 | 编译指定 PLC 并结构化返回错误数、警告数与网络/块级诊断信息 |
| `tia_save_project` | 生命周期 | 保存当前已连接的 TIA 项目 |
| `tia_close_project` | 生命周期 | 关闭当前项目（可选关闭由 MCP 启动的 TIA 实例） |

## 环境前提

1. Windows 64 位系统，已安装 **.NET Framework 4.8**。
2. 已安装 **Siemens TIA Portal（推荐 V20，支持 SIMATIC SD；V16~V19 亦可用基础与 SCL/XML 工具）** 及其 **Openness** 组件。
3. 当前 Windows 用户已加入本地用户组 **`Siemens TIA Openness`**（修改用户组后需注销重新登录生效）。
4. 若 TIA 安装在自定义路径，可设置环境变量 `TIA_OPENNESS_DLL` 指向 `Siemens.Engineering.dll`。

## 快速接入

### 1. 在 KAgent 中一键安装（推荐）
打开 **KAgent → 设置 → MCP 服务 → 点击「西门子 TIA 预设」→ 点击「独立通道热更新/安装」** 即可自动从本仓库 Releases 拉取并挂载全部 16 个工具；同时可在 **Skills 技能** 页点击 **「TIA 规范模板」**（或导入 [docs/siemens-tia-v20-skill.md](docs/siemens-tia-v20-skill.md)）。

### 2. 在 Claude Desktop / Cursor 等通用 MCP 客户端中接入
下载 [Releases](https://github.com/datastruct1/Siemens.Tia.McpServer/releases) 中的 `Siemens.McpServer-vX.Y.Z-win-x64.zip` 解压后，在客户端 MCP 配置中添加：

```json
{
  "mcpServers": {
    "siemens-tia": {
      "command": "C:\\Tools\\Siemens.McpServer\\Siemens.McpServer.exe"
    }
  }
}
```

## 从源码构建

```powershell
git clone https://github.com/datastruct1/Siemens.Tia.McpServer.git
cd Siemens.Tia.McpServer
dotnet build src/Siemens.McpServer/Siemens.McpServer.csproj -c Release
```

## License

[MIT](LICENSE)