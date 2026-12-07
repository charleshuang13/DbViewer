# DbViewer

一个用 C# / WinForms（.NET 10）编写的轻量数据库查看器，支持 **SQLite、SQL Server、MySQL / MariaDB、PostgreSQL**。

## 功能

- **打开数据库**：工具栏 **打开数据库…**（或 `Ctrl+O`）选择任意 SQLite 文件（`.db / .sqlite / .sqlite3 / .db3`），也可以把文件直接拖进窗口，或用 `DbViewer.exe 路径\我的.db` 启动即打开；打开过的文件会记进连接列表，下次一键连回。
- **连接管理**：保存多个连接配置（JSON，位于 `%APPDATA%\DbViewer\connections.json`），支持新建 / 编辑 / 删除 / 启动时自动重连上次使用的连接。
- **对象浏览**：左侧树按“表 / 视图”分组，懒加载列、索引、外键。
- **数据浏览**：服务端分页（LIMIT/OFFSET 或 OFFSET…FETCH）、点击列头排序、表内关键字搜索（忽略二进制列）、自定义 `WHERE` 过滤。
- **行编辑**：新增 / 编辑 / 删除行；更新与删除始终按主键定位，视图或无主键表自动只读；按列类型解析输入（整数、小数、布尔、日期、GUID、二进制 `0x…`）。
- **SQL 编辑器**：`Ctrl+Enter` / `F5` 执行，支持多语句多结果集，`取消` 可中断长时间查询，失败时显示原始错误。
- **SQL 自动补全**：输入表名、视图名、列名、别名或常用函数时弹出候选（`↑` / `↓` 选择，`Enter` / `Tab` 接受，`Esc` 关闭，`Ctrl+Space` 手动触发）；写 `c.` 时按表别名定位列，连接成功后会在后台预读各表列信息，绿色 `表` / `视图` / `列` / `函数` 标签区分候选项。
- **语句解释**：`Ctrl+Shift+E`（或工具栏 **解释**）解释选中 / 光标所在语句：结构分解、访问对象、过滤与排序、风险提示（`SELECT *`、无 `LIMIT`、无 `WHERE` 的 `UPDATE` / `DELETE` 等），并生成只读的 `EXPLAIN` 语句供复制；PostgreSQL 可勾选 `EXPLAIN ANALYZE` 真的执行一次执行计划。
- **语法与快捷键帮助**：`F1`（或工具栏 **帮助**）打开三页帮助：常用语法、补全与快捷键、各数据库差异（标识符引用、分页、字符串连接、日期函数等），可一键复制当前页。
- **导出**：当前页或查询结果可导出 CSV / JSON / SQL INSERT / Markdown；整表可流式导出 CSV（不会一次性载入内存）。
- **其他**：查询历史（最近 100 条，持久化）、DDL 查看与复制、示例数据库一键生成。

## 界面截图

| 打开数据库 | 数据浏览 |
| --- | --- |
| ![打开数据库](docs/ui-smoke-open.png) | ![数据](docs/ui-smoke-data.png) |

| 表结构 | SQL 查询 | 行编辑 |
| --- | --- | --- |
| ![表结构](docs/ui-smoke-schema.png) | ![SQL](docs/ui-smoke-sql.png) | ![行编辑](docs/ui-smoke-roweditor.png) |

| SQL 自动补全 | 语句解释 | 语法与快捷键 |
| --- | --- | --- |
| ![SQL 自动补全](docs/ui-smoke-sqlcompletion.png) | ![语句解释](docs/ui-smoke-sqlexplain.png) | ![语法与快捷键](docs/ui-smoke-sqlhelp.png) |

## 环境要求

- Windows 10 / 11（WinForms 界面，只能在 Windows 上运行）
- [.NET 10 SDK](https://dotnet.microsoft.com/download)（`dotnet --version` 应显示 10.0.x）

## 运行

```powershell
git clone https://github.com/<your-name>/DbViewer.git
cd DbViewer
dotnet build
dotnet run
```

启动时没有已保存的连接，程序会直接弹出“打开 SQLite 数据库”对话框，选一个 `.db / .sqlite` 文件即可开始浏览；取消也不会退出，可随时点工具栏 **打开数据库…**（`Ctrl+O`）或直接把文件拖进窗口。

连接 SQL Server / MySQL / PostgreSQL：点工具栏 **连接服务器…**，选类型、填连接字符串，可先“测试连接”再保存。

示例数据库：菜单 **文件 → 打开示例数据库**，程序会在 `%APPDATA%\DbViewer\sample.db` 生成一份含 4 张表 / 1 个视图 / 160 条订单的演示库并自动连接。

## 只读保护（默认开）

第一次打开数据库时是只读的：**新增行 / 编辑行 / 删除行**都会提示，SQL 编辑器里带 `INSERT / UPDATE / DELETE / DDL` 的语句也会被拦下（`SqlGuard` 按分号切句只看每句首词，字符串和注释里的关键字不会误报）。

要改数据：菜单 **数据 → 只读保护** 取消勾选，然后重新连接一次（SQLite 需要重开连接才能切到读写模式）。

| 数据库 | 只读怎么实现 |
| --- | --- |
| SQLite | 连接串 `Mode=ReadOnly` —— 物理只读，驱动层写不进去 |
| SQL Server / MySQL / PostgreSQL | 界面层拦截；用其它客户端仍然可以写，这是"防误操作"而不是"防越权" |

## SQL 编辑器快捷键

| 快捷键 | 作用 |
| --- | --- |
| `Ctrl+Enter` / `F5` | 执行编辑器中的语句（多语句显示多个结果页） |
| `Ctrl+Space` | 手动触发补全；`↑` / `↓` 选择，`Enter` / `Tab` 接受，`Esc` 关闭 |
| `Ctrl+Shift+E` | 解释选中语句；没有选中时解释光标所在语句 |
| `F1` | 打开语法 / 快捷键 / 方言差异帮助 |

补全弹窗不会抢走编辑器焦点，输入时自动刷新候选；候选只来自当前连接的元数据缓存，不会为补全额外查询数据库（连接成功后在后台一次预读）。

## 自测

```powershell
dotnet run -- --selftest   # 核心层：建库、元数据、分页、增删改、导出、字面量、SQL 补全与解释
dotnet run -- --uitest     # 真实 WinForms 界面：连接、树、网格、翻页、搜索、SQL、补全 / 解释 / 帮助，并输出截图
```

两个命令都会把结果写入当前目录的 `selftest.log` / `ui-smoke.log`，退出码 0 表示全部通过。界面冒烟测试使用 `%TEMP%` 下的临时目录，不会改写你真实的 `%APPDATA%\DbViewer` 连接配置。

## 结构

```
Core/                 与界面无关的核心逻辑
  DbProvider.cs       方言抽象：标识符引用、分页 SQL、字面量、连接创建
  ProviderCatalog.cs  四种数据库的元数据与示例连接串
  SchemaService*.cs   元数据读取（每种数据库一个 partial 文件）
  DataBrowser.cs      分页 / 过滤 / 排序 SQL 生成
  QueryService.cs     任意 SQL 执行（多结果集 + 取消）
  DataEditor.cs       参数化 INSERT / UPDATE / DELETE（始终带主键条件）
  ExportService.cs    CSV / JSON / SQL / Markdown 与流式导出
  DdlBuilder.cs       由元数据生成 CREATE TABLE 脚本
  SqlTokenizer.cs     SQL 分词、语句边界与字符串 / 注释识别
  SqlCompletion.cs    补全上下文（表、别名、限定列）与候选排序
  SqlExplainer.cs     语句结构、访问对象与风险提示
  SampleDatabase.cs   示例 SQLite 库生成
  SelfTest.cs         核心层自测
UI/
  MainForm*.cs        主窗口（布局、连接、打开文件、树、数据、SQL、对话框）
  MainForm.SqlEditor.cs  SQL 补全、语句解释与帮助的接线
  ConnectionForm.cs   新建 / 编辑连接
  RowEditorForm.cs    行编辑器
  SqlCompletionPopup.cs 不抢焦点的补全候选列表
  SqlExplainForm.cs   语句解释与执行计划
  SqlHelpForm.cs      语法 / 快捷键 / 方言帮助
  UiSmokeTest.cs      界面冒烟测试
```

## 说明 / 限制

- SQL Server、MySQL、PostgreSQL 的元数据查询按各自 `information_schema` / `sys` 目录编写，但本地没有对应实例，未做真实服务器联机验证；SQLite 全流程已通过自动化测试。
- 关键字搜索通过把列转成文本后 `LIKE`（PostgreSQL 用 `ILIKE`），大表上较慢，建议改用 `WHERE` 过滤。
- 更新 / 删除必须能定位主键；没有主键的表只允许新增与查询。
- 计算列 / 生成列 / `rowversion` 会在元数据里标出来并自动排除，不会被写进 INSERT/UPDATE；PostgreSQL 的 `is_generated` 需要 12 及以上版本。
- 导出整表 CSV 走 `SELECT *`（含当前关键字与过滤条件），不带排序。

## 许可

[MIT](LICENSE) © 2026 Charles Huang
