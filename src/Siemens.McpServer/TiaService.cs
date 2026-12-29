using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Siemens.McpServer
{
    /// <summary>
    /// 面向 TIA Portal Openness（优先 V20，兼容 V16~V20）的 MCP 工具服务。
    /// 所有 Openness API 调用均路由到单线程 STA 调度器执行。
    /// </summary>
    internal sealed class TiaService : IDisposable
    {
        private readonly StaDispatcher _sta = new StaDispatcher();
        private dynamic _tiaPortal;
        private dynamic _currentProject;
        private bool _launchedByUs;

        public JArray GetTools()
        {
            return new JArray
            {
                new JObject
                {
                    ["name"] = "tia_ping",
                    ["description"] = "检查西门子 TIA Portal MCP 服务状态、进程位数（需 64 位）、STA 线程、Openness DLL 探测结果及当前已连接项目。",
                    ["inputSchema"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject()
                    }
                },
                new JObject
                {
                    ["name"] = "tia_list_instances",
                    ["description"] = "列出本机当前正在运行的 TIA Portal 进程实例（PID、界面模式与已打开的项目路径）。",
                    ["inputSchema"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject()
                    }
                },
                new JObject
                {
                    ["name"] = "tia_connect",
                    ["description"] = "附加到正在运行的 TIA Portal 实例，或按路径打开 .ap20/.apXX 项目。若不传参数，默认附加到首个正在运行的 TIA 实例。",
                    ["inputSchema"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject
                        {
                            ["process_id"] = new JObject
                            {
                                ["type"] = "integer",
                                ["description"] = "可选：要附加的 TIA Portal 进程 PID（可先通过 tia_list_instances 获取）"
                            },
                            ["project_path"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：要直接打开的 TIA 项目文件绝对路径（如 D:\\Proj\\Demo.ap20）"
                            },
                            ["with_ui"] = new JObject
                            {
                                ["type"] = "boolean",
                                ["description"] = "仅当通过 project_path 新建实例打开项目时生效，是否显示 TIA 界面，默认 true"
                            }
                        }
                    }
                },
                new JObject
                {
                    ["name"] = "tia_list_devices",
                    ["description"] = "列出当前已连接 TIA 项目中的设备、PLC 站点与软件容器信息。",
                    ["inputSchema"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject()
                    }
                },
                new JObject
                {
                    ["name"] = "tia_list_blocks",
                    ["description"] = "递归列出指定 PLC 下的全部 OB / FB / FC / DB 程序块（含分组路径、编号、编程语言与一致性状态）。",
                    ["inputSchema"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject
                        {
                            ["plc_name"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：PLC 名称（留空默认取项目中第一个 PLC）"
                            }
                        }
                    }
                },
                new JObject
                {
                    ["name"] = "tia_export_block",
                    ["description"] = "将指定程序块导出为传统 Openness SimaticML XML 文件（兜底格式；读写 SCL 优先用 tia_export_scl_source，读写 LAD/FBD/DB 优先用 tia_export_block_sd 的 SIMATIC SD .s7dcl 文本格式）。",
                    ["inputSchema"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject
                        {
                            ["block_name"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "要导出的程序块名称，例如 Main 或 FB_Motor"
                            },
                            ["plc_name"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：PLC 名称（留空默认取第一个 PLC）"
                            },
                            ["output_path"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：导出 XML 文件路径（留空默认保存到系统临时目录 KAgentTiaExports）"
                            }
                        },
                        ["required"] = new JArray("block_name")
                    }
                },
                new JObject
                {
                    ["name"] = "tia_import_block",
                    ["description"] = "从传统 Openness SimaticML XML 文件导入/覆盖程序块到指定分组（兜底格式；写入 SCL 优先用 tia_import_scl_source，写入 LAD/FBD 优先用 tia_import_block_sd 的 SIMATIC SD .s7dcl 格式）。",
                    ["inputSchema"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject
                        {
                            ["xml_path"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "要导入的 Openness XML 文件绝对路径"
                            },
                            ["plc_name"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：PLC 名称（留空默认取第一个 PLC）"
                            },
                            ["group_path"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：目标块分组路径（用 / 分隔，如 Drives/Motors；留空导入到根目录）"
                            }
                        },
                        ["required"] = new JArray("xml_path")
                    }
                },
                new JObject
                {
                    ["name"] = "tia_export_block_sd",
                    ["description"] = "【推荐：LAD/FBD/DB/SCL】使用 TIA Portal V20+ SIMATIC SD 格式导出程序块为可读文本文件（.s7dcl 代码结构 + .s7res 多语言注释），极大简化 LAD 梯形图等图形块的阅读与修改。",
                    ["inputSchema"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject
                        {
                            ["block_name"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "要导出的程序块名称，例如 Main 或 LAD_FC_Main"
                            },
                            ["plc_name"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：PLC 名称（留空默认取第一个 PLC）"
                            },
                            ["output_dir"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：导出目录绝对路径（留空默认保存到系统临时目录 KAgentTiaExports\\sd）"
                            }
                        },
                        ["required"] = new JArray("block_name")
                    }
                },
                new JObject
                {
                    ["name"] = "tia_import_block_sd",
                    ["description"] = "【推荐：写入 LAD/FBD 图形块】从 SIMATIC SD（.s7dcl / .s7res）导入或覆盖程序块（TIA Portal V20+）。可传磁盘上的 s7dcl_path，也可直接传 s7dcl_code 文本（+ block_name）一键导入。",
                    ["inputSchema"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject
                        {
                            ["s7dcl_path"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：已有的 .s7dcl 文件绝对路径（与 s7dcl_code 二选一；若同目录有同名 .s7res 会自动一并导入）"
                            },
                            ["s7dcl_code"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：直接传入的 SIMATIC SD (.s7dcl) 完整文本内容（与 s7dcl_path 二选一）"
                            },
                            ["s7res_code"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：配合 s7dcl_code 使用的 .s7res 多语言注释资源文本"
                            },
                            ["block_name"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "当直接传 s7dcl_code 时用于命名临时 .s7dcl 文件的块名（留空默认尝试从代码首部解析）"
                            },
                            ["plc_name"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：PLC 名称（留空默认取第一个 PLC）"
                            },
                            ["group_path"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：目标块分组路径（用 / 分隔，如 Drives/Motors；留空导入到根目录）"
                            },
                            ["override_existing"] = new JObject
                            {
                                ["type"] = "boolean",
                                ["description"] = "同名块已存在时是否覆盖，默认 true"
                            }
                        }
                    }
                },
                new JObject
                {
                    ["name"] = "tia_export_scl_source",
                    ["description"] = "【推荐：读 SCL / DB】将指定 SCL 程序块或数据块直接导出为纯 .scl 文本源码（不带冗长 XML 标签）。注：LAD/FBD 图形块请使用 tia_export_block_sd。",
                    ["inputSchema"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject
                        {
                            ["block_name"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "要导出源码的 SCL 块或 DB 名称"
                            },
                            ["plc_name"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：PLC 名称（留空默认取第一个 PLC）"
                            },
                            ["output_path"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：输出 .scl 文件路径（留空默认保存到系统临时目录 KAgentTiaExports\\scl）"
                            },
                            ["with_dependencies"] = new JObject
                            {
                                ["type"] = "boolean",
                                ["description"] = "是否连带导出依赖块/UDT，默认 false"
                            }
                        },
                        ["required"] = new JArray("block_name")
                    }
                },
                new JObject
                {
                    ["name"] = "tia_import_scl_source",
                    ["description"] = "【推荐：写 SCL 文本】从纯 .scl 源码导入外部源并自动生成/覆盖 OB/FB/FC/DB/UDT 块（无需手写 XML）。支持传磁盘 scl_path 或直接传 scl_code 文本，默认生成后自动清理临时外部源。",
                    ["inputSchema"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject
                        {
                            ["scl_path"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：本地 .scl/.udt/.db 源码文件绝对路径（与 scl_code 二选一）"
                            },
                            ["scl_code"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：直接传入的纯 SCL 源码文本（与 scl_path 二选一）"
                            },
                            ["source_name"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：外部源名称（如 FB_Motor.scl；留空自动生成）"
                            },
                            ["plc_name"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：PLC 名称（留空默认取第一个 PLC）"
                            },
                            ["keep_external_source"] = new JObject
                            {
                                ["type"] = "boolean",
                                ["description"] = "生成块后是否在 TIA 项目的「外部源文件」目录保留该源文件，默认 false（自动清理）"
                            }
                        }
                    }
                },
                new JObject
                {
                    ["name"] = "tia_create_block_group",
                    ["description"] = "在指定 PLC 的程序块目录下创建分组文件夹（支持多级路径如 Drives/Motors，已存在的层级会自动跳过）。",
                    ["inputSchema"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject
                        {
                            ["group_path"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "要创建的分组路径，用 / 分隔，例如 Drives/Motors"
                            },
                            ["plc_name"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：PLC 名称（留空默认取第一个 PLC）"
                            }
                        },
                        ["required"] = new JArray("group_path")
                    }
                },
                new JObject
                {
                    ["name"] = "tia_delete_block",
                    ["description"] = "从指定 PLC 中删除指定名称的程序块（高危操作）。",
                    ["inputSchema"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject
                        {
                            ["block_name"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "要删除的程序块名称"
                            },
                            ["plc_name"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：PLC 名称（留空默认取第一个 PLC）"
                            }
                        },
                        ["required"] = new JArray("block_name")
                    }
                },
                new JObject
                {
                    ["name"] = "tia_compile_plc",
                    ["description"] = "编译指定 PLC 软件并结构化返回编译结果、错误数、警告数与具体报错信息。",
                    ["inputSchema"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject
                        {
                            ["plc_name"] = new JObject
                            {
                                ["type"] = "string",
                                ["description"] = "可选：PLC 名称（留空默认取第一个 PLC）"
                            }
                        }
                    }
                },
                new JObject
                {
                    ["name"] = "tia_save_project",
                    ["description"] = "保存当前已连接的 TIA Portal 项目。",
                    ["inputSchema"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject()
                    }
                },
                new JObject
                {
                    ["name"] = "tia_close_project",
                    ["description"] = "关闭当前已连接的 TIA 项目（可选同时退出由 MCP 启动的 TIA Portal 实例）。",
                    ["inputSchema"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject
                        {
                            ["close_tia"] = new JObject
                            {
                                ["type"] = "boolean",
                                ["description"] = "是否同时关闭由 MCP 启动的 TIA Portal 进程，默认 false（仅关闭项目）"
                            },
                            ["force_close_tia"] = new JObject
                            {
                                ["type"] = "boolean",
                                ["description"] = "即使 TIA 实例不是由 MCP 启动的也强制关闭，默认 false"
                            }
                        }
                    }
                }
            };
        }

        public async Task<Tuple<string, bool>> CallToolAsync(string name, JObject arguments)
        {
            if (string.IsNullOrWhiteSpace(name))
                return Tuple.Create("工具名称不能为空。", true);

            try
            {
                return await _sta.InvokeAsync(() => DispatchOnSta(name, arguments ?? new JObject()))
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                var root = UnwrapException(ex);
                Console.Error.WriteLine($"[TiaService] {name} failed: {root}");
                return Tuple.Create($"执行 {name} 失败：{root.Message}", true);
            }
        }

        private Tuple<string, bool> DispatchOnSta(string name, JObject args)
        {
            switch (name)
            {
                case "tia_ping":
                    return HandlePing();
                case "tia_list_instances":
                    return HandleListInstances();
                case "tia_connect":
                    return HandleConnect(args);
                case "tia_list_devices":
                    return HandleListDevices();
                case "tia_list_blocks":
                    return HandleListBlocks(args);
                case "tia_export_block":
                    return HandleExportBlock(args);
                case "tia_import_block":
                    return HandleImportBlock(args);
                case "tia_export_block_sd":
                    return HandleExportBlockSd(args);
                case "tia_import_block_sd":
                    return HandleImportBlockSd(args);
                case "tia_export_scl_source":
                    return HandleExportSclSource(args);
                case "tia_import_scl_source":
                    return HandleImportSclSource(args);
                case "tia_create_block_group":
                    return HandleCreateBlockGroup(args);
                case "tia_delete_block":
                    return HandleDeleteBlock(args);
                case "tia_compile_plc":
                    return HandleCompilePlc(args);
                case "tia_save_project":
                    return HandleSaveProject();
                case "tia_close_project":
                    return HandleCloseProject(args);
                default:
                    return Tuple.Create($"未知的 MCP 工具：{name}", true);
            }
        }

        private Tuple<string, bool> HandlePing()
        {
            OpennessLoader.EnsureLoaded();
            var runningCount = 0;
            if (OpennessLoader.IsAvailable)
            {
                try
                {
                    runningCount = GetTiaProcesses().Count;
                }
                catch
                {
                    runningCount = -1;
                }
            }

            var obj = new JObject
            {
                ["status"] = "online",
                ["bitness"] = IntPtr.Size * 8,
                ["clrVersion"] = Environment.Version.ToString(),
                ["apartmentState"] = Thread.CurrentThread.GetApartmentState().ToString(),
                ["opennessAvailable"] = OpennessLoader.IsAvailable,
                ["opennessVersion"] = OpennessLoader.DetectedVersion,
                ["opennessDllPath"] = OpennessLoader.DllPath,
                ["opennessError"] = OpennessLoader.LoadError,
                ["runningTiaInstances"] = runningCount,
                ["connectedProject"] = GetConnectedProjectSummary(),
                ["timestamp"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            };
            return Tuple.Create(obj.ToString(Formatting.Indented), false);
        }

        private Tuple<string, bool> HandleListInstances()
        {
            if (!EnsureOpennessReady(out var err))
                return Tuple.Create(err, true);

            var arr = new JArray();
            foreach (dynamic proc in GetTiaProcesses())
            {
                arr.Add(new JObject
                {
                    ["pid"] = (int)proc.Id,
                    ["mode"] = proc.Mode?.ToString() ?? string.Empty,
                    ["projectPath"] = proc.ProjectPath != null ? (string)proc.ProjectPath.FullName : string.Empty,
                    ["acquisitionTime"] = ((DateTime)proc.AcquisitionTime).ToString("yyyy-MM-dd HH:mm:ss")
                });
            }

            var res = new JObject
            {
                ["count"] = arr.Count,
                ["instances"] = arr
            };
            return Tuple.Create(res.ToString(Formatting.Indented), false);
        }

        private Tuple<string, bool> HandleConnect(JObject args)
        {
            if (!EnsureOpennessReady(out var err))
                return Tuple.Create(err, true);

            var pidToken = args["process_id"];
            var projectPath = ((string)args["project_path"])?.Trim();
            var withUi = args["with_ui"]?.Value<bool>() ?? true;

            if (!string.IsNullOrWhiteSpace(projectPath))
            {
                if (!File.Exists(projectPath))
                    return Tuple.Create($"项目文件不存在：{projectPath}", true);

                var tiaType = OpennessLoader.GetTypeRequired("Siemens.Engineering.TiaPortal");
                var modeType = OpennessLoader.GetTypeRequired("Siemens.Engineering.TiaPortalMode");
                var modeEnum = Enum.Parse(modeType, withUi ? "WithUserInterface" : "WithoutUserInterface");

                _tiaPortal = Activator.CreateInstance(tiaType, new object[] { modeEnum });
                _launchedByUs = true;
                _currentProject = _tiaPortal.Projects.Open(new FileInfo(projectPath));
            }
            else
            {
                var processes = GetTiaProcesses();
                if (processes.Count == 0)
                    return Tuple.Create("本机未检测到正在运行的 TIA Portal 实例。请先打开 TIA Portal，或传入 project_path 直接打开项目。", true);

                dynamic chosen = null;
                if (pidToken != null && pidToken.Type == JTokenType.Integer)
                {
                    var targetPid = pidToken.Value<int>();
                    foreach (dynamic p in processes)
                    {
                        if ((int)p.Id == targetPid)
                        {
                            chosen = p;
                            break;
                        }
                    }
                    if (chosen == null)
                        return Tuple.Create($"未找到 PID={targetPid} 的 TIA Portal 实例。", true);
                }
                else
                {
                    foreach (dynamic p in processes)
                    {
                        if (p.ProjectPath != null)
                        {
                            chosen = p;
                            break;
                        }
                    }
                    if (chosen == null)
                        chosen = processes[0];
                }

                _tiaPortal = chosen.Attach();
                _launchedByUs = false;
                _currentProject = null;
                foreach (dynamic proj in (IEnumerable)_tiaPortal.Projects)
                {
                    _currentProject = proj;
                    break;
                }
            }

            var result = new JObject
            {
                ["connected"] = true,
                ["launchedByMcp"] = _launchedByUs,
                ["project"] = GetConnectedProjectSummary()
            };
            if (_currentProject == null)
            {
                result["note"] = "已成功附加到 TIA Portal，但该实例当前尚未打开任何项目。";
            }
            return Tuple.Create(result.ToString(Formatting.Indented), false);
        }

        private Tuple<string, bool> HandleListDevices()
        {
            if (!EnsureProjectConnected(out var err))
                return Tuple.Create(err, true);

            var devicesArr = new JArray();
            CollectDevices((IEnumerable)_currentProject.Devices, string.Empty, devicesArr);
            CollectDeviceGroups((IEnumerable)_currentProject.DeviceGroups, string.Empty, devicesArr);

            var res = new JObject
            {
                ["project"] = (string)_currentProject.Name,
                ["count"] = devicesArr.Count,
                ["devices"] = devicesArr
            };
            return Tuple.Create(res.ToString(Formatting.Indented), false);
        }

        private Tuple<string, bool> HandleListBlocks(JObject args)
        {
            if (!EnsureProjectConnected(out var err))
                return Tuple.Create(err, true);

            var plcName = ((string)args["plc_name"])?.Trim();
            var plc = FindPlcSoftware(plcName, out var resolvedPlcName, out var plcErr);
            if (plc == null)
                return Tuple.Create(plcErr, true);

            var blocksArr = new JArray();
            CollectBlocks((object)plc.BlockGroup, string.Empty, blocksArr);

            var res = new JObject
            {
                ["plc"] = resolvedPlcName,
                ["count"] = blocksArr.Count,
                ["blocks"] = blocksArr
            };
            return Tuple.Create(res.ToString(Formatting.Indented), false);
        }

        private Tuple<string, bool> HandleExportBlock(JObject args)
        {
            if (!EnsureProjectConnected(out var err))
                return Tuple.Create(err, true);

            var blockName = ((string)args["block_name"])?.Trim();
            if (string.IsNullOrWhiteSpace(blockName))
                return Tuple.Create("缺少参数 block_name。", true);

            var plcName = ((string)args["plc_name"])?.Trim();
            var plc = FindPlcSoftware(plcName, out var resolvedPlcName, out var plcErr);
            if (plc == null)
                return Tuple.Create(plcErr, true);

            var block = FindBlockByName((object)plc.BlockGroup, blockName);
            if (block == null)
                return Tuple.Create($"在 PLC「{resolvedPlcName}」中未找到名为「{blockName}」的程序块。", true);

            var outputPath = ((string)args["output_path"])?.Trim();
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                var safeName = SanitizeFileName(blockName);
                var exportDir = Path.Combine(Path.GetTempPath(), "KAgentTiaExports");
                Directory.CreateDirectory(exportDir);
                outputPath = Path.Combine(exportDir, safeName + ".xml");
            }
            else
            {
                var dir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
            }

            if (File.Exists(outputPath))
                File.Delete(outputPath);

            var exportOptType = OpennessLoader.GetTypeRequired("Siemens.Engineering.ExportOptions");
            var withDefaults = Enum.Parse(exportOptType, "WithDefaults");
            InvokeMethodRequired(
                block,
                "Export",
                new object[] { new FileInfo(outputPath), withDefaults },
                new[] { typeof(FileInfo), exportOptType });

            var xml = File.ReadAllText(outputPath, Encoding.UTF8);
            const int previewLimit = 6000;
            var truncated = xml.Length > previewLimit;
            var preview = truncated
                ? xml.Substring(0, previewLimit) + "\n...[XML 较长，已截断，完整内容请用 read_file 读取 exportPath]"
                : xml;

            var res = new JObject
            {
                ["plc"] = resolvedPlcName,
                ["block"] = blockName,
                ["exportPath"] = outputPath,
                ["fileBytes"] = new FileInfo(outputPath).Length,
                ["truncated"] = truncated,
                ["xmlPreview"] = preview
            };
            return Tuple.Create(res.ToString(Formatting.Indented), false);
        }

        private Tuple<string, bool> HandleImportBlock(JObject args)
        {
            if (!EnsureProjectConnected(out var err))
                return Tuple.Create(err, true);

            var xmlPath = ((string)args["xml_path"])?.Trim();
            if (string.IsNullOrWhiteSpace(xmlPath) || !File.Exists(xmlPath))
                return Tuple.Create($"XML 文件不存在：{xmlPath}", true);

            var plcName = ((string)args["plc_name"])?.Trim();
            var plc = FindPlcSoftware(plcName, out var resolvedPlcName, out var plcErr);
            if (plc == null)
                return Tuple.Create(plcErr, true);

            var groupPath = ((string)args["group_path"])?.Trim();
            string groupErr;
            var targetGroupObj = ResolveBlockGroup((object)plc.BlockGroup, groupPath, out groupErr);
            if (targetGroupObj == null)
                return Tuple.Create(groupErr, true);

            dynamic targetGroup = targetGroupObj;
            var importOptType = OpennessLoader.GetTypeRequired("Siemens.Engineering.ImportOptions");
            var overrideOpt = Enum.Parse(importOptType, "Override");
            object blocksCollection = targetGroup.Blocks;
            var imported = InvokeMethodRequired(
                blocksCollection,
                "Import",
                new object[] { new FileInfo(xmlPath), overrideOpt },
                new[] { typeof(FileInfo), importOptType });

            var importedNames = new JArray();
            if (imported is IEnumerable list)
            {
                foreach (dynamic item in list)
                {
                    importedNames.Add((string)item.Name);
                }
            }

            var res = new JObject
            {
                ["plc"] = resolvedPlcName,
                ["groupPath"] = groupPath ?? string.Empty,
                ["xmlPath"] = xmlPath,
                ["importedBlocks"] = importedNames
            };
            return Tuple.Create(res.ToString(Formatting.Indented), false);
        }

        private Tuple<string, bool> HandleCompilePlc(JObject args)
        {
            if (!EnsureProjectConnected(out var err))
                return Tuple.Create(err, true);

            var plcName = ((string)args["plc_name"])?.Trim();
            var plc = FindPlcSoftware(plcName, out var resolvedPlcName, out var plcErr);
            if (plc == null)
                return Tuple.Create(plcErr, true);

            var compilableType = OpennessLoader.GetTypeRequired("Siemens.Engineering.Compiler.ICompilable");
            var compilable = OpennessLoader.GetEngineeringService((object)plc, "Siemens.Engineering.Compiler.ICompilable");
            if (compilable == null)
                return Tuple.Create($"无法获取 PLC「{resolvedPlcName}」的 ICompilable 编译服务。", true);

            var compileMethod = compilableType.GetMethod("Compile", Type.EmptyTypes);
            if (compileMethod == null)
                return Tuple.Create("未找到 ICompilable.Compile() 方法。", true);

            dynamic compileResult = compileMethod.Invoke(compilable, null);
            var messagesArr = new JArray();
            CollectCompilerMessages((IEnumerable)compileResult.Messages, messagesArr, 100);

            var res = new JObject
            {
                ["plc"] = resolvedPlcName,
                ["state"] = compileResult.State?.ToString() ?? string.Empty,
                ["errorCount"] = (int)compileResult.ErrorCount,
                ["warningCount"] = (int)compileResult.WarningCount,
                ["messages"] = messagesArr
            };
            return Tuple.Create(res.ToString(Formatting.Indented), false);
        }

        private Tuple<string, bool> HandleSaveProject()
        {
            if (!EnsureProjectConnected(out var err))
                return Tuple.Create(err, true);

            _currentProject.Save();
            var res = new JObject
            {
                ["saved"] = true,
                ["project"] = (string)_currentProject.Name,
                ["timestamp"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            };
            return Tuple.Create(res.ToString(Formatting.Indented), false);
        }

        private Tuple<string, bool> HandleExportBlockSd(JObject args)
        {
            if (!EnsureProjectConnected(out var err))
                return Tuple.Create(err, true);

            var blockName = ((string)args["block_name"])?.Trim();
            if (string.IsNullOrWhiteSpace(blockName))
                return Tuple.Create("缺少参数 block_name。", true);

            var plcName = ((string)args["plc_name"])?.Trim();
            var plc = FindPlcSoftware(plcName, out var resolvedPlcName, out var plcErr);
            if (plc == null)
                return Tuple.Create(plcErr, true);

            var block = FindBlockByName((object)plc.BlockGroup, blockName);
            if (block == null)
                return Tuple.Create($"在 PLC「{resolvedPlcName}」中未找到名为「{blockName}」的程序块。", true);

            var outputDir = ((string)args["output_dir"])?.Trim();
            if (string.IsNullOrWhiteSpace(outputDir))
            {
                outputDir = Path.Combine(Path.GetTempPath(), "KAgentTiaExports", "sd");
            }
            Directory.CreateDirectory(outputDir);

            var baseName = SanitizeFileName(blockName);
            var expectedS7dcl = Path.Combine(outputDir, baseName + ".s7dcl");
            var expectedS7res = Path.Combine(outputDir, baseName + ".s7res");
            if (File.Exists(expectedS7dcl)) File.Delete(expectedS7dcl);
            if (File.Exists(expectedS7res)) File.Delete(expectedS7res);

            var dirInfo = new DirectoryInfo(outputDir);
            var exportResult = InvokeExportAsDocuments(block, dirInfo, baseName);

            var state = TryReadPropertyString(exportResult, "State");
            var messagesArr = ExtractDocumentMessages(exportResult);
            var exportedFiles = ExtractExportedDocumentPaths(exportResult);

            var s7dclPath = exportedFiles.FirstOrDefault(p => p.EndsWith(".s7dcl", StringComparison.OrdinalIgnoreCase))
                ?? (File.Exists(expectedS7dcl) ? expectedS7dcl : string.Empty);
            var s7resPath = exportedFiles.FirstOrDefault(p => p.EndsWith(".s7res", StringComparison.OrdinalIgnoreCase))
                ?? (File.Exists(expectedS7res) ? expectedS7res : string.Empty);

            var s7dclContent = !string.IsNullOrEmpty(s7dclPath) && File.Exists(s7dclPath)
                ? File.ReadAllText(s7dclPath, Encoding.UTF8)
                : string.Empty;
            var s7resContent = !string.IsNullOrEmpty(s7resPath) && File.Exists(s7resPath)
                ? File.ReadAllText(s7resPath, Encoding.UTF8)
                : string.Empty;

            const int previewLimit = 8000;
            var truncated = s7dclContent.Length > previewLimit;
            var s7dclPreview = truncated
                ? s7dclContent.Substring(0, previewLimit) + "\n...[内容较长，已截断，完整内容请用 read_file 读取 s7dclPath]"
                : s7dclContent;

            var res = new JObject
            {
                ["plc"] = resolvedPlcName,
                ["block"] = blockName,
                ["format"] = "SIMATIC_SD",
                ["state"] = state,
                ["exportDir"] = outputDir,
                ["s7dclPath"] = s7dclPath,
                ["s7resPath"] = s7resPath,
                ["truncated"] = truncated,
                ["s7dclPreview"] = s7dclPreview,
                ["messages"] = messagesArr
            };
            if (!string.IsNullOrEmpty(s7resContent))
            {
                res["s7resPreview"] = s7resContent.Length > 2000
                    ? s7resContent.Substring(0, 2000) + "\n...[已截断]"
                    : s7resContent;
            }
            return Tuple.Create(res.ToString(Formatting.Indented), false);
        }

        private Tuple<string, bool> HandleImportBlockSd(JObject args)
        {
            if (!EnsureProjectConnected(out var err))
                return Tuple.Create(err, true);

            var s7dclPath = ((string)args["s7dcl_path"])?.Trim();
            var s7dclCode = (string)args["s7dcl_code"];
            var s7resCode = (string)args["s7res_code"];
            var requestedBlockName = ((string)args["block_name"])?.Trim();
            var overrideExisting = args["override_existing"]?.Value<bool>() ?? true;

            string tempDir = null;
            string sourceDir;
            string baseName;

            try
            {
                if (!string.IsNullOrWhiteSpace(s7dclPath))
                {
                    if (!File.Exists(s7dclPath))
                        return Tuple.Create($"SIMATIC SD 文件不存在：{s7dclPath}", true);

                    sourceDir = Path.GetDirectoryName(s7dclPath);
                    baseName = Path.GetFileNameWithoutExtension(s7dclPath);
                }
                else if (!string.IsNullOrWhiteSpace(s7dclCode))
                {
                    var inferred = !string.IsNullOrWhiteSpace(requestedBlockName)
                        ? requestedBlockName
                        : TryExtractBlockNameFromSource(s7dclCode);
                    if (string.IsNullOrWhiteSpace(inferred))
                        inferred = "SD_Block_" + DateTime.Now.ToString("HHmmss");

                    baseName = SanitizeFileName(inferred);
                    tempDir = Path.Combine(Path.GetTempPath(), "KAgentTiaExports", "sd_import_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    Directory.CreateDirectory(tempDir);
                    sourceDir = tempDir;

                    // SIMATIC SD 文件使用 UTF-8 编码
                    var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
                    File.WriteAllText(Path.Combine(tempDir, baseName + ".s7dcl"), s7dclCode, utf8NoBom);
                    if (!string.IsNullOrWhiteSpace(s7resCode))
                    {
                        File.WriteAllText(Path.Combine(tempDir, baseName + ".s7res"), s7resCode, utf8NoBom);
                    }
                }
                else
                {
                    return Tuple.Create("请传入 s7dcl_path 或 s7dcl_code 参数（二选一）。", true);
                }

                var plcName = ((string)args["plc_name"])?.Trim();
                var plc = FindPlcSoftware(plcName, out var resolvedPlcName, out var plcErr);
                if (plc == null)
                    return Tuple.Create(plcErr, true);

                var groupPath = ((string)args["group_path"])?.Trim();
                string groupErr;
                var targetGroupObj = ResolveBlockGroup((object)plc.BlockGroup, groupPath, out groupErr);
                if (targetGroupObj == null)
                    return Tuple.Create(groupErr, true);

                dynamic targetGroup = targetGroupObj;
                object blocksCollection = targetGroup.Blocks;

                var importResult = InvokeImportFromDocuments(blocksCollection, new DirectoryInfo(sourceDir), baseName, overrideExisting);
                var state = TryReadPropertyString(importResult, "State");
                var messagesArr = ExtractDocumentMessages(importResult);
                var importedNames = ExtractImportedBlockNames(importResult);

                var res = new JObject
                {
                    ["plc"] = resolvedPlcName,
                    ["groupPath"] = groupPath ?? string.Empty,
                    ["format"] = "SIMATIC_SD",
                    ["sourceDir"] = sourceDir,
                    ["fileName"] = baseName,
                    ["state"] = state,
                    ["importedBlocks"] = importedNames,
                    ["messages"] = messagesArr
                };

                var isErrorState = string.Equals(state, "Error", StringComparison.OrdinalIgnoreCase);
                return Tuple.Create(res.ToString(Formatting.Indented), isErrorState);
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempDir) && Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                }
            }
        }

        private Tuple<string, bool> HandleExportSclSource(JObject args)
        {
            if (!EnsureProjectConnected(out var err))
                return Tuple.Create(err, true);

            var blockName = ((string)args["block_name"])?.Trim();
            if (string.IsNullOrWhiteSpace(blockName))
                return Tuple.Create("缺少参数 block_name。", true);

            var plcName = ((string)args["plc_name"])?.Trim();
            var plc = FindPlcSoftware(plcName, out var resolvedPlcName, out var plcErr);
            if (plc == null)
                return Tuple.Create(plcErr, true);

            var block = FindBlockByName((object)plc.BlockGroup, blockName);
            if (block == null)
                return Tuple.Create($"在 PLC「{resolvedPlcName}」中未找到名为「{blockName}」的程序块。", true);

            var outputPath = ((string)args["output_path"])?.Trim();
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                var safeName = SanitizeFileName(blockName);
                var exportDir = Path.Combine(Path.GetTempPath(), "KAgentTiaExports", "scl");
                Directory.CreateDirectory(exportDir);
                outputPath = Path.Combine(exportDir, safeName + ".scl");
            }
            else
            {
                var dir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
            }

            if (File.Exists(outputPath))
                File.Delete(outputPath);

            var withDeps = args["with_dependencies"]?.Value<bool>() ?? false;
            object externalSourceGroup = plc.ExternalSourceGroup;
            if (externalSourceGroup == null)
                return Tuple.Create($"PLC「{resolvedPlcName}」不支持 ExternalSourceGroup。", true);

            var generateMethod = externalSourceGroup.GetType()
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m =>
                {
                    if (m.Name != "GenerateSource")
                        return false;
                    var ps = m.GetParameters();
                    return ps.Length == 3 &&
                           ps[1].ParameterType == typeof(FileInfo) &&
                           ps[2].ParameterType.IsEnum;
                });

            if (generateMethod == null)
                return Tuple.Create("当前 Openness 版本未找到 ExternalSourceGroup.GenerateSource 方法。", true);

            var firstParamType = generateMethod.GetParameters()[0].ParameterType;
            var elemType = firstParamType.IsGenericType
                ? firstParamType.GetGenericArguments()[0]
                : typeof(object);

            if (!elemType.IsInstanceOfType(block))
            {
                return Tuple.Create(
                    $"程序块「{blockName}」（类型 {block.GetType().Name}）不支持导出为 .scl 外部源。若为 LAD/FBD 图形块，请改用 tia_export_block_sd 导出 SIMATIC SD (.s7dcl) 格式。",
                    true);
            }

            var blocksArray = Array.CreateInstance(elemType, 1);
            blocksArray.SetValue(block, 0);

            var genOptType = generateMethod.GetParameters()[2].ParameterType;
            var genOpt = ParseEnumFlexible(genOptType, withDeps ? "WithDependencies" : "None");

            generateMethod.Invoke(externalSourceGroup, new object[] { blocksArray, new FileInfo(outputPath), genOpt });

            var sclText = File.Exists(outputPath) ? File.ReadAllText(outputPath, Encoding.UTF8) : string.Empty;
            const int previewLimit = 8000;
            var truncated = sclText.Length > previewLimit;
            var preview = truncated
                ? sclText.Substring(0, previewLimit) + "\n...[源码较长，已截断，完整内容请用 read_file 读取 exportPath]"
                : sclText;

            var res = new JObject
            {
                ["plc"] = resolvedPlcName,
                ["block"] = blockName,
                ["format"] = "SCL",
                ["exportPath"] = outputPath,
                ["fileBytes"] = File.Exists(outputPath) ? new FileInfo(outputPath).Length : 0L,
                ["truncated"] = truncated,
                ["sclPreview"] = preview
            };
            return Tuple.Create(res.ToString(Formatting.Indented), false);
        }

        private Tuple<string, bool> HandleImportSclSource(JObject args)
        {
            if (!EnsureProjectConnected(out var err))
                return Tuple.Create(err, true);

            var sclPath = ((string)args["scl_path"])?.Trim();
            var sclCode = (string)args["scl_code"];
            var requestedSourceName = ((string)args["source_name"])?.Trim();
            var keepExternalSource = args["keep_external_source"]?.Value<bool>() ?? false;

            string tempFile = null;
            string effectivePath;
            string sourceName;

            try
            {
                if (!string.IsNullOrWhiteSpace(sclPath))
                {
                    if (!File.Exists(sclPath))
                        return Tuple.Create($"SCL 源码文件不存在：{sclPath}", true);

                    effectivePath = Path.GetFullPath(sclPath);
                    sourceName = string.IsNullOrWhiteSpace(requestedSourceName)
                        ? Path.GetFileName(effectivePath)
                        : requestedSourceName;
                }
                else if (!string.IsNullOrWhiteSpace(sclCode))
                {
                    var inferredName = !string.IsNullOrWhiteSpace(requestedSourceName)
                        ? requestedSourceName
                        : TryExtractBlockNameFromSource(sclCode);
                    if (string.IsNullOrWhiteSpace(inferredName))
                        inferredName = "KAgent_SCL_" + DateTime.Now.ToString("HHmmss");

                    var safeName = SanitizeFileName(Path.GetFileNameWithoutExtension(inferredName));
                    sourceName = safeName + ".scl";

                    var tempDir = Path.Combine(Path.GetTempPath(), "KAgentTiaExports", "scl_import");
                    Directory.CreateDirectory(tempDir);
                    tempFile = Path.Combine(tempDir, safeName + "_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".scl");
                    // 使用 UTF-8 with BOM，确保 TIA Portal 正确识别中文块名与中文注释
                    File.WriteAllText(tempFile, sclCode, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                    effectivePath = tempFile;
                }
                else
                {
                    return Tuple.Create("请传入 scl_path 或 scl_code 参数（二选一）。", true);
                }

                var plcName = ((string)args["plc_name"])?.Trim();
                var plc = FindPlcSoftware(plcName, out var resolvedPlcName, out var plcErr);
                if (plc == null)
                    return Tuple.Create(plcErr, true);

                dynamic externalSourceGroup = plc.ExternalSourceGroup;
                if (externalSourceGroup == null)
                    return Tuple.Create($"PLC「{resolvedPlcName}」不支持 ExternalSourceGroup。", true);

                object externalSourcesObj = externalSourceGroup.ExternalSources;
                dynamic externalSources = externalSourcesObj;

                // 若已存在同名外部源先删除，避免 CreateFromFile 报冲突
                try
                {
                    dynamic existing = externalSources.Find(sourceName);
                    if (existing != null)
                        existing.Delete();
                }
                catch
                {
                    // 忽略查找异常
                }

                object createdSourceObj = InvokeMethodRequired(
                    externalSourcesObj,
                    "CreateFromFile",
                    new object[] { sourceName, effectivePath },
                    new[] { typeof(string), typeof(string) });

                try
                {
                    var genResult = InvokeGenerateBlocksFromSource(createdSourceObj);
                    var generatedNames = new JArray();
                    if (genResult is IEnumerable list)
                    {
                        foreach (dynamic item in list)
                        {
                            try { generatedNames.Add((string)item.Name); } catch { }
                        }
                    }

                    var inferredFromCode = !string.IsNullOrWhiteSpace(sclCode)
                        ? TryExtractBlockNameFromSource(sclCode)
                        : (File.Exists(effectivePath) ? TryExtractBlockNameFromSource(File.ReadAllText(effectivePath, Encoding.UTF8)) : string.Empty);
                    var res = new JObject
                    {
                        ["plc"] = resolvedPlcName,
                        ["format"] = "SCL",
                        ["sourceName"] = sourceName,
                        ["sourcePath"] = effectivePath,
                        ["keptExternalSource"] = keepExternalSource,
                        ["generatedBlocks"] = generatedNames,
                        ["targetBlockName"] = inferredFromCode,
                        ["note"] = generatedNames.Count == 0
                            ? "GenerateBlocksFromSource 在覆盖已有块或部分 Openness 版本下返回为空属正常现象，请用 tia_compile_plc 或 tia_export_scl_source 验证。"
                            : string.Empty
                    };
                    return Tuple.Create(res.ToString(Formatting.Indented), false);
                }
                finally
                {
                    if (!keepExternalSource && createdSourceObj != null)
                    {
                        try
                        {
                            dynamic dynSrc = createdSourceObj;
                            dynSrc.Delete();
                        }
                        catch
                        {
                            // 忽略临时外部源清理失败
                        }
                    }
                }
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempFile) && File.Exists(tempFile))
                {
                    try { File.Delete(tempFile); } catch { }
                }
            }
        }

        private Tuple<string, bool> HandleCreateBlockGroup(JObject args)
        {
            if (!EnsureProjectConnected(out var err))
                return Tuple.Create(err, true);

            var groupPath = ((string)args["group_path"])?.Trim();
            if (string.IsNullOrWhiteSpace(groupPath))
                return Tuple.Create("缺少参数 group_path。", true);

            var plcName = ((string)args["plc_name"])?.Trim();
            var plc = FindPlcSoftware(plcName, out var resolvedPlcName, out var plcErr);
            if (plc == null)
                return Tuple.Create(plcErr, true);

            var segments = groupPath.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
                return Tuple.Create("group_path 不能为空。", true);

            object currentObj = plc.BlockGroup;
            var createdSegments = new JArray();
            foreach (var seg in segments)
            {
                dynamic current = currentObj;
                object matched = null;
                foreach (dynamic sub in (IEnumerable)current.Groups)
                {
                    if (string.Equals((string)sub.Name, seg, StringComparison.OrdinalIgnoreCase))
                    {
                        matched = (object)sub;
                        break;
                    }
                }
                if (matched == null)
                {
                    object groupsObj = current.Groups;
                    matched = InvokeMethodRequired(
                        groupsObj,
                        "Create",
                        new object[] { seg },
                        new[] { typeof(string) });
                    createdSegments.Add(seg);
                }
                currentObj = matched;
            }

            var res = new JObject
            {
                ["plc"] = resolvedPlcName,
                ["groupPath"] = string.Join("/", segments),
                ["createdSegments"] = createdSegments
            };
            return Tuple.Create(res.ToString(Formatting.Indented), false);
        }

        private Tuple<string, bool> HandleDeleteBlock(JObject args)
        {
            if (!EnsureProjectConnected(out var err))
                return Tuple.Create(err, true);

            var blockName = ((string)args["block_name"])?.Trim();
            if (string.IsNullOrWhiteSpace(blockName))
                return Tuple.Create("缺少参数 block_name。", true);

            var plcName = ((string)args["plc_name"])?.Trim();
            var plc = FindPlcSoftware(plcName, out var resolvedPlcName, out var plcErr);
            if (plc == null)
                return Tuple.Create(plcErr, true);

            var block = FindBlockByName((object)plc.BlockGroup, blockName);
            if (block == null)
                return Tuple.Create($"在 PLC「{resolvedPlcName}」中未找到名为「{blockName}」的程序块。", true);

            var blockType = block.GetType().Name;
            InvokeMethodRequired(block, "Delete", null, Type.EmptyTypes);

            var res = new JObject
            {
                ["plc"] = resolvedPlcName,
                ["deletedBlock"] = blockName,
                ["blockType"] = blockType
            };
            return Tuple.Create(res.ToString(Formatting.Indented), false);
        }

        private Tuple<string, bool> HandleCloseProject(JObject args)
        {
            if (!EnsureOpennessReady(out var err))
                return Tuple.Create(err, true);

            var closeTia = args["close_tia"]?.Value<bool>() ?? false;
            var forceCloseTia = args["force_close_tia"]?.Value<bool>() ?? false;

            var closedProjectName = string.Empty;
            if (_currentProject != null)
            {
                try { closedProjectName = (string)_currentProject.Name; } catch { }
                try { _currentProject.Close(); } catch { }
                _currentProject = null;
            }

            var closedTiaInstance = false;
            if ((closeTia && _launchedByUs) || forceCloseTia)
            {
                if (_tiaPortal != null)
                {
                    try
                    {
                        (_tiaPortal as IDisposable)?.Dispose();
                        closedTiaInstance = true;
                    }
                    catch
                    {
                        // 忽略关闭异常
                    }
                    _tiaPortal = null;
                    _launchedByUs = false;
                }
            }

            var res = new JObject
            {
                ["closedProject"] = closedProjectName,
                ["closedTiaInstance"] = closedTiaInstance,
                ["note"] = !closedTiaInstance && closeTia && !forceCloseTia
                    ? "该 TIA Portal 实例并非由 MCP 启动，出于安全默认未关闭其窗口（如需强制关闭请传 force_close_tia=true）。"
                    : string.Empty
            };
            return Tuple.Create(res.ToString(Formatting.Indented), false);
        }

        #region Openness Helpers

        private bool EnsureOpennessReady(out string error)
        {
            OpennessLoader.EnsureLoaded();
            if (!OpennessLoader.IsAvailable)
            {
                error = OpennessLoader.LoadError +
                        " 若 TIA Portal 安装在自定义目录，可设置环境变量 TIA_OPENNESS_DLL 指向 Siemens.Engineering.dll。";
                return false;
            }
            if (IntPtr.Size != 8)
            {
                error = "当前 Siemens.McpServer 运行在 32 位模式，TIA Portal Openness V20 要求 64 位进程。";
                return false;
            }
            error = string.Empty;
            return true;
        }

        private bool EnsureProjectConnected(out string error)
        {
            if (!EnsureOpennessReady(out error))
                return false;

            if (_currentProject == null)
            {
                error = "尚未连接到 TIA Portal 项目，请先调用 tia_connect。";
                return false;
            }
            return true;
        }

        private List<object> GetTiaProcesses()
        {
            var tiaType = OpennessLoader.GetTypeRequired("Siemens.Engineering.TiaPortal");
            var method = tiaType.GetMethod("GetProcesses", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            var raw = method?.Invoke(null, null) as IEnumerable;
            var list = new List<object>();
            if (raw != null)
            {
                foreach (var item in raw)
                {
                    if (item != null)
                        list.Add(item);
                }
            }
            return list;
        }

        private JToken GetConnectedProjectSummary()
        {
            if (_currentProject == null)
                return JValue.CreateNull();

            try
            {
                return new JObject
                {
                    ["name"] = (string)_currentProject.Name,
                    ["path"] = _currentProject.Path != null ? (string)_currentProject.Path.FullName : string.Empty
                };
            }
            catch
            {
                return JValue.CreateNull();
            }
        }

        private void CollectDevices(IEnumerable devices, string groupPrefix, JArray output)
        {
            if (devices == null)
                return;

            foreach (dynamic device in devices)
            {
                var deviceName = (string)device.Name;
                var plcNames = new List<string>();
                var itemsArr = new JArray();

                foreach (dynamic item in (IEnumerable)device.DeviceItems)
                {
                    var itemName = (string)item.Name;
                    var typeId = string.Empty;
                    try { typeId = (string)item.TypeIdentifier ?? string.Empty; } catch { }

                    var softwareObj = TryGetPlcSoftwareFromItem((object)item);
                    if (softwareObj != null)
                    {
                        dynamic software = softwareObj;
                        var swName = (string)software.Name;
                        plcNames.Add(swName);
                        itemsArr.Add(new JObject
                        {
                            ["name"] = itemName,
                            ["typeIdentifier"] = typeId,
                            ["plcSoftware"] = swName
                        });
                    }
                    else if (!string.IsNullOrEmpty(typeId))
                    {
                        itemsArr.Add(new JObject
                        {
                            ["name"] = itemName,
                            ["typeIdentifier"] = typeId
                        });
                    }
                }

                output.Add(new JObject
                {
                    ["name"] = deviceName,
                    ["group"] = groupPrefix,
                    ["hasPlcSoftware"] = plcNames.Count > 0,
                    ["plcNames"] = new JArray(plcNames),
                    ["items"] = itemsArr
                });
            }
        }

        private void CollectDeviceGroups(IEnumerable groups, string prefix, JArray output)
        {
            if (groups == null)
                return;

            foreach (dynamic group in groups)
            {
                var name = (string)group.Name;
                var nextPrefix = string.IsNullOrEmpty(prefix) ? name : (prefix + "/" + name);
                CollectDevices((IEnumerable)group.Devices, nextPrefix, output);
                CollectDeviceGroups((IEnumerable)group.Groups, nextPrefix, output);
            }
        }

        private sealed class PlcEntry
        {
            public string PlcName { get; set; }
            public string DeviceName { get; set; }
            public object Software { get; set; }
        }

        private dynamic FindPlcSoftware(string requestedPlcName, out string resolvedName, out string error)
        {
            resolvedName = string.Empty;
            error = string.Empty;

            var allPlcs = new List<PlcEntry>();
            CollectPlcSoftwares((IEnumerable)_currentProject.Devices, allPlcs);
            CollectPlcSoftwaresFromGroups((IEnumerable)_currentProject.DeviceGroups, allPlcs);

            if (allPlcs.Count == 0)
            {
                error = "当前 TIA 项目中未找到任何 PLC 软件（PlcSoftware）。";
                return null;
            }

            if (string.IsNullOrWhiteSpace(requestedPlcName))
            {
                resolvedName = allPlcs[0].PlcName;
                return allPlcs[0].Software;
            }

            foreach (var entry in allPlcs)
            {
                if (string.Equals(entry.PlcName, requestedPlcName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(entry.DeviceName, requestedPlcName, StringComparison.OrdinalIgnoreCase))
                {
                    resolvedName = entry.PlcName;
                    return entry.Software;
                }
            }

            var available = string.Join(", ", allPlcs.Select(p => p.PlcName));
            error = $"未找到名为「{requestedPlcName}」的 PLC。当前可用：{available}";
            return null;
        }

        private void CollectPlcSoftwares(IEnumerable devices, List<PlcEntry> list)
        {
            if (devices == null)
                return;

            foreach (dynamic device in devices)
            {
                var devName = (string)device.Name;
                foreach (dynamic item in (IEnumerable)device.DeviceItems)
                {
                    var swObj = TryGetPlcSoftwareFromItem((object)item);
                    if (swObj != null)
                    {
                        dynamic sw = swObj;
                        var swName = (string)sw.Name;
                        list.Add(new PlcEntry
                        {
                            PlcName = swName,
                            DeviceName = devName,
                            Software = swObj
                        });
                    }
                }
            }
        }

        private void CollectPlcSoftwaresFromGroups(IEnumerable groups, List<PlcEntry> list)
        {
            if (groups == null)
                return;

            foreach (dynamic group in groups)
            {
                CollectPlcSoftwares((IEnumerable)group.Devices, list);
                CollectPlcSoftwaresFromGroups((IEnumerable)group.Groups, list);
            }
        }

        private static object TryGetPlcSoftwareFromItem(object deviceItem)
        {
            dynamic container = OpennessLoader.GetEngineeringService(
                deviceItem,
                "Siemens.Engineering.HW.Features.SoftwareContainer");
            if (container == null)
                return null;

            object software = container.Software;
            if (software == null)
                return null;

            var plcType = OpennessLoader.EngineeringAssembly?.GetType("Siemens.Engineering.SW.PlcSoftware", false);
            if (plcType != null && plcType.IsInstanceOfType(software))
                return software;

            return null;
        }

        private static void CollectBlocks(object blockGroupObj, string groupPath, JArray output)
        {
            if (blockGroupObj == null)
                return;

            dynamic blockGroup = blockGroupObj;
            foreach (dynamic block in (IEnumerable)blockGroup.Blocks)
            {
                object blockObj = block;
                var info = new JObject
                {
                    ["name"] = (string)block.Name,
                    ["group"] = groupPath,
                    ["type"] = blockObj.GetType().Name
                };
                try { info["number"] = (int)block.Number; } catch { }
                try { info["language"] = block.ProgrammingLanguage?.ToString() ?? string.Empty; } catch { }
                try { info["isConsistent"] = (bool)block.IsConsistent; } catch { }
                output.Add(info);
            }

            foreach (dynamic sub in (IEnumerable)blockGroup.Groups)
            {
                var subName = (string)sub.Name;
                var nextPath = string.IsNullOrEmpty(groupPath) ? subName : (groupPath + "/" + subName);
                CollectBlocks((object)sub, nextPath, output);
            }
        }

        private static object FindBlockByName(object blockGroupObj, string blockName)
        {
            if (blockGroupObj == null)
                return null;

            dynamic blockGroup = blockGroupObj;
            foreach (dynamic block in (IEnumerable)blockGroup.Blocks)
            {
                if (string.Equals((string)block.Name, blockName, StringComparison.OrdinalIgnoreCase))
                    return (object)block;
            }

            foreach (dynamic sub in (IEnumerable)blockGroup.Groups)
            {
                var found = FindBlockByName((object)sub, blockName);
                if (found != null)
                    return found;
            }
            return null;
        }

        private static object ResolveBlockGroup(object rootGroupObj, string groupPath, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(groupPath))
                return rootGroupObj;

            object currentObj = rootGroupObj;
            var segments = groupPath.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var seg in segments)
            {
                dynamic current = currentObj;
                object matched = null;
                foreach (dynamic sub in (IEnumerable)current.Groups)
                {
                    if (string.Equals((string)sub.Name, seg, StringComparison.OrdinalIgnoreCase))
                    {
                        matched = (object)sub;
                        break;
                    }
                }
                if (matched == null)
                {
                    error = $"未找到程序块分组「{groupPath}」（缺失层级：{seg}）。";
                    return null;
                }
                currentObj = matched;
            }
            return currentObj;
        }

        private static void CollectCompilerMessages(IEnumerable messages, JArray output, int maxItems)
        {
            if (messages == null || output.Count >= maxItems)
                return;

            foreach (dynamic msg in messages)
            {
                if (output.Count >= maxItems)
                    break;

                var state = string.Empty;
                var path = string.Empty;
                var desc = string.Empty;
                try { state = msg.State?.ToString() ?? string.Empty; } catch { }
                try { path = msg.Path?.ToString() ?? string.Empty; } catch { }
                try { desc = msg.Description?.ToString() ?? string.Empty; } catch { }

                if (!string.IsNullOrWhiteSpace(desc))
                {
                    output.Add(new JObject
                    {
                        ["state"] = state,
                        ["path"] = path,
                        ["description"] = desc
                    });
                }

                try
                {
                    CollectCompilerMessages((IEnumerable)msg.Messages, output, maxItems);
                }
                catch
                {
                    // 部分编译消息节点无子节点
                }
            }
        }

        private static object InvokeExportAsDocuments(object block, DirectoryInfo outputDir, string baseName)
        {
            var methods = block.GetType()
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.Name == "ExportAsDocuments")
                .ToList();

            if (methods.Count == 0)
            {
                throw new NotSupportedException(
                    "当前 TIA Portal Openness 版本或该程序块不支持 ExportAsDocuments（SIMATIC SD .s7dcl 需要 TIA Portal V20 及以上）。请改用 tia_export_scl_source 或 tia_export_block。");
            }

            var twoArg = methods.FirstOrDefault(m =>
            {
                var ps = m.GetParameters();
                return ps.Length == 2 && ps[0].ParameterType == typeof(DirectoryInfo) && ps[1].ParameterType == typeof(string);
            });
            if (twoArg != null)
            {
                return twoArg.Invoke(block, new object[] { outputDir, baseName });
            }

            var threeArg = methods.FirstOrDefault(m =>
            {
                var ps = m.GetParameters();
                return ps.Length == 3 && ps[0].ParameterType == typeof(DirectoryInfo) && ps[1].ParameterType == typeof(string) && ps[2].ParameterType.IsEnum;
            });
            if (threeArg != null)
            {
                var opt = ParseEnumFlexible(threeArg.GetParameters()[2].ParameterType, "None", "WithDefaults");
                return threeArg.Invoke(block, new object[] { outputDir, baseName, opt });
            }

            throw new MissingMethodException(
                "未匹配到 ExportAsDocuments 重载，可用签名：" + FormatMethodSignatures(methods));
        }

        private static object InvokeImportFromDocuments(object blocksCollection, DirectoryInfo sourceDir, string baseName, bool overrideExisting)
        {
            var methods = blocksCollection.GetType()
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.Name == "ImportFromDocuments")
                .ToList();

            if (methods.Count == 0)
            {
                throw new NotSupportedException(
                    "当前 TIA Portal Openness 版本不支持 ImportFromDocuments（SIMATIC SD .s7dcl 需要 TIA Portal V20 及以上）。请改用 tia_import_scl_source 或 tia_import_block。");
            }

            // 优先匹配 3 参重载 (DirectoryInfo, string, <ImportDocumentOptions/ImportOptions>)
            var threeArg = methods.FirstOrDefault(m =>
            {
                var ps = m.GetParameters();
                return ps.Length == 3 &&
                       ps[0].ParameterType == typeof(DirectoryInfo) &&
                       ps[1].ParameterType == typeof(string) &&
                       ps[2].ParameterType.IsEnum;
            });
            if (threeArg != null)
            {
                var optType = threeArg.GetParameters()[2].ParameterType;
                var opt = overrideExisting
                    ? ParseEnumFlexible(optType, "Override", "None")
                    : ParseEnumFlexible(optType, "None");
                return threeArg.Invoke(blocksCollection, new object[] { sourceDir, baseName, opt });
            }

            var twoArg = methods.FirstOrDefault(m =>
            {
                var ps = m.GetParameters();
                return ps.Length == 2 &&
                       ps[0].ParameterType == typeof(DirectoryInfo) &&
                       ps[1].ParameterType == typeof(string);
            });
            if (twoArg != null)
            {
                return twoArg.Invoke(blocksCollection, new object[] { sourceDir, baseName });
            }

            throw new MissingMethodException(
                "未匹配到 ImportFromDocuments 重载，可用签名：" + FormatMethodSignatures(methods));
        }

        private static object InvokeGenerateBlocksFromSource(object externalSource)
        {
            var methods = externalSource.GetType()
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.Name == "GenerateBlocksFromSource")
                .ToList();

            if (methods.Count == 0)
                throw new MissingMethodException(externalSource.GetType().FullName, "GenerateBlocksFromSource");

            var zeroArg = methods.FirstOrDefault(m => m.GetParameters().Length == 0);
            if (zeroArg != null)
                return zeroArg.Invoke(externalSource, null);

            var oneArgEnum = methods.FirstOrDefault(m => m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.IsEnum);
            if (oneArgEnum != null)
            {
                var opt = ParseEnumFlexible(oneArgEnum.GetParameters()[0].ParameterType, "None");
                return oneArgEnum.Invoke(externalSource, new object[] { opt });
            }

            throw new MissingMethodException(
                "未匹配到 GenerateBlocksFromSource 重载，可用签名：" + FormatMethodSignatures(methods));
        }

        private static object ParseEnumFlexible(Type enumType, params string[] preferredNames)
        {
            foreach (var name in preferredNames)
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(name))
                        return Enum.Parse(enumType, name, ignoreCase: true);
                }
                catch
                {
                    // 尝试下一个候选枚举名
                }
            }
            var values = Enum.GetValues(enumType);
            return values.Length > 0 ? values.GetValue(0) : Activator.CreateInstance(enumType);
        }

        private static string FormatMethodSignatures(IEnumerable<MethodInfo> methods)
        {
            return string.Join("; ", methods.Select(m =>
                m.Name + "(" + string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name)) + ")"));
        }

        private static string TryReadPropertyString(object obj, string propName)
        {
            if (obj == null)
                return string.Empty;
            try
            {
                var prop = obj.GetType().GetProperty(propName, BindingFlags.Public | BindingFlags.Instance);
                return prop?.GetValue(obj)?.ToString() ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static List<string> ExtractExportedDocumentPaths(object exportResult)
        {
            var list = new List<string>();
            if (exportResult == null)
                return list;

            string[] candidateProps = { "ExportedDocuments", "Documents", "Files" };
            foreach (var propName in candidateProps)
            {
                try
                {
                    var prop = exportResult.GetType().GetProperty(propName, BindingFlags.Public | BindingFlags.Instance);
                    var val = prop?.GetValue(exportResult) as IEnumerable;
                    if (val == null)
                        continue;

                    foreach (var item in val)
                    {
                        if (item is FileInfo fi)
                            list.Add(fi.FullName);
                        else if (item != null)
                        {
                            var fullName = TryReadPropertyString(item, "FullName");
                            list.Add(string.IsNullOrEmpty(fullName) ? item.ToString() : fullName);
                        }
                    }
                    if (list.Count > 0)
                        break;
                }
                catch
                {
                    // 忽略属性探测异常
                }
            }
            return list;
        }

        private static JArray ExtractImportedBlockNames(object importResult)
        {
            var arr = new JArray();
            if (importResult == null)
                return arr;

            string[] candidateProps = { "ImportedPlcBlocks", "ImportedBlocks", "Blocks" };
            foreach (var propName in candidateProps)
            {
                try
                {
                    var prop = importResult.GetType().GetProperty(propName, BindingFlags.Public | BindingFlags.Instance);
                    var val = prop?.GetValue(importResult) as IEnumerable;
                    if (val == null)
                        continue;

                    foreach (var item in val)
                    {
                        var name = TryReadPropertyString(item, "Name");
                        if (!string.IsNullOrWhiteSpace(name))
                            arr.Add(name);
                    }
                    if (arr.Count > 0)
                        return arr;
                }
                catch
                {
                    // 忽略属性探测异常
                }
            }

            if (importResult is IEnumerable directList)
            {
                foreach (var item in directList)
                {
                    var name = TryReadPropertyString(item, "Name");
                    if (!string.IsNullOrWhiteSpace(name))
                        arr.Add(name);
                }
            }
            return arr;
        }

        private static JArray ExtractDocumentMessages(object docResult)
        {
            var arr = new JArray();
            if (docResult == null)
                return arr;

            try
            {
                var prop = docResult.GetType().GetProperty("Messages", BindingFlags.Public | BindingFlags.Instance);
                var messages = prop?.GetValue(docResult) as IEnumerable;
                if (messages != null)
                {
                    CollectCompilerMessages(messages, arr, 100);
                }
            }
            catch
            {
                // 忽略消息解析失败
            }
            return arr;
        }

        private static string TryExtractBlockNameFromSource(string code)
        {
            if (string.IsNullOrWhiteSpace(code))
                return string.Empty;

            var lines = code.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            string[] keywords = { "FUNCTION_BLOCK", "ORGANIZATION_BLOCK", "DATA_BLOCK", "FUNCTION", "TYPE" };
            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                foreach (var kw in keywords)
                {
                    if (!line.StartsWith(kw + " ", StringComparison.OrdinalIgnoreCase) &&
                        !line.StartsWith(kw + "\t", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var rest = line.Substring(kw.Length).Trim();
                    if (rest.StartsWith("\"", StringComparison.Ordinal))
                    {
                        var endQuote = rest.IndexOf('"', 1);
                        if (endQuote > 1)
                            return rest.Substring(1, endQuote - 1).Trim();
                    }
                    else
                    {
                        var token = rest.Split(new[] { ' ', '\t', ':', ';' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                        if (!string.IsNullOrWhiteSpace(token))
                            return token.Trim();
                    }
                }
            }
            return string.Empty;
        }

        private static object InvokeMethodRequired(object target, string methodName, object[] args, Type[] paramTypes)
        {
            if (target == null)
                throw new InvalidOperationException($"目标对象为空，无法调用 {methodName}。");

            var method = target.GetType().GetMethod(
                methodName,
                BindingFlags.Public | BindingFlags.Instance,
                null,
                paramTypes,
                null);

            if (method == null)
            {
                throw new MissingMethodException(target.GetType().FullName, methodName);
            }

            return method.Invoke(target, args);
        }

        private static Exception UnwrapException(Exception ex)
        {
            var cur = ex;
            while (cur != null)
            {
                if (cur is TargetInvocationException tie && tie.InnerException != null)
                {
                    cur = tie.InnerException;
                    continue;
                }
                if (cur is AggregateException ae && ae.InnerExceptions.Count == 1 && ae.InnerException != null)
                {
                    cur = ae.InnerException;
                    continue;
                }
                break;
            }
            return cur ?? ex;
        }

        private static string SanitizeFileName(string raw)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(raw.Length);
            foreach (var ch in raw)
            {
                sb.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
            }
            return sb.ToString();
        }

        #endregion

        public void Dispose()
        {
            // 不主动关闭用户已打开的 TIA Portal 窗口；仅清理托管引用
            _currentProject = null;
            _tiaPortal = null;
            _sta.Dispose();
        }
    }
}
