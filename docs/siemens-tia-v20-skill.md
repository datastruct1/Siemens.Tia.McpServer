---
name: 西门子 TIA Portal V20 工程开发规范
description: 配合 Siemens.Tia.McpServer 使用，指导 AI Agent 规范读写 SCL 与 SIMATIC SD (.s7dcl) LAD 梯形图。
enabled: true
---

当已挂载 `tia_*` MCP 工具且操作西门子 TIA Portal / S7-1200 / S7-1500 项目时，请遵循：

1. **工具选择优先级**
   - 读写 **SCL / DB**：优先使用 `tia_export_scl_source` 与 `tia_import_scl_source`（纯 `.scl` 文本，无需手拼 XML）。
   - 读写 **LAD / FBD 梯形图**：优先使用 `tia_export_block_sd` 与 `tia_import_block_sd`（TIA Portal V20 SIMATIC SD `.s7dcl` 文本格式）。
   - 仅当目标块不支持上述两种格式时，回退使用 `tia_export_block` / `tia_import_block`（Openness XML）。

2. **SIMATIC SD（`.s7dcl`）符号规范**
   - 块内局部接口变量（`VAR_INPUT` / `VAR_OUTPUT` / `VAR_IN_OUT` / `VAR_TEMP` / `VAR`）**必须使用 `#` 前缀**（如 `Contact( #Start )`）。
   - 带双引号的 `"Symbol"` 表示全局符号或 DB 变量，切勿用于局部接口变量。

3. **S7-1200 / S7-1500 编程铁律**
   - **严禁在 `FC` 中用 `VAR_TEMP` 保存跨扫描周期状态**（如起保停自锁、边沿、计数、定时状态）。
   - 需要保持状态时使用 **`FB` + `VAR`（Static 静态变量）**；若要求使用 `FC` 且需读写外部状态位，应将参数声明为 **`VAR_IN_OUT`**。
   - 每次写入/修改块后调用 `tia_compile_plc` 验证 0 错误；未经用户确认不自动调用 `tia_save_project`。