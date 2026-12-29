using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Text;

namespace Siemens.McpServer
{
    internal class Program
    {
        static void Main(string[] args)
        {
            // stdio MCP 协议要求 UTF-8 无 BOM，且 stdout 只能输出合法 JSON-RPC
            var utf8NoBom = new UTF8Encoding(false);
            Console.InputEncoding = utf8NoBom;
            Console.OutputEncoding = utf8NoBom;

            Console.Error.WriteLine("[Siemens.McpServer] started.");

            using (var service = new TiaService())
            {
                string line;
                while ((line = Console.In.ReadLine()) != null)
                {
                    line = line.TrimStart('\uFEFF');
                    if (string.IsNullOrWhiteSpace(line))
                        continue;

                    JObject req;
                    try
                    {
                        req = JObject.Parse(line);
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine("[Siemens.McpServer] invalid JSON: " + ex.Message);
                        WriteResponse(new JObject
                        {
                            ["jsonrpc"] = "2.0",
                            ["id"] = null,
                            ["error"] = new JObject
                            {
                                ["code"] = -32700,
                                ["message"] = "Parse error"
                            }
                        });
                        continue;
                    }

                    var id = req["id"];
                    var method = (string)req["method"];
                    var @params = req["params"] as JObject;

                    if (string.Equals(method, "initialize", StringComparison.Ordinal))
                    {
                        WriteResponse(new JObject
                        {
                            ["jsonrpc"] = "2.0",
                            ["id"] = id,
                            ["result"] = new JObject
                            {
                                ["protocolVersion"] = "2024-11-05",
                                ["capabilities"] = new JObject
                                {
                                    ["tools"] = new JObject()
                                },
                                ["serverInfo"] = new JObject
                                {
                                    ["name"] = "Siemens.McpServer",
                                    ["version"] = "1.1.0"
                                }
                            }
                        });
                    }
                    else if (string.Equals(method, "notifications/initialized", StringComparison.Ordinal))
                    {
                        // 通知无需回复
                    }
                    else if (string.Equals(method, "tools/list", StringComparison.Ordinal))
                    {
                        WriteResponse(new JObject
                        {
                            ["jsonrpc"] = "2.0",
                            ["id"] = id,
                            ["result"] = new JObject
                            {
                                ["tools"] = service.GetTools()
                            }
                        });
                    }
                    else if (string.Equals(method, "tools/call", StringComparison.Ordinal))
                    {
                        var toolName = (string)@params?["name"];
                        var arguments = @params?["arguments"] as JObject ?? new JObject();
                        try
                        {
                            var callResult = service.CallToolAsync(toolName, arguments).GetAwaiter().GetResult();
                            WriteResponse(new JObject
                            {
                                ["jsonrpc"] = "2.0",
                                ["id"] = id,
                                ["result"] = new JObject
                                {
                                    ["content"] = new JArray
                                    {
                                        new JObject
                                        {
                                            ["type"] = "text",
                                            ["text"] = callResult.Item1
                                        }
                                    },
                                    ["isError"] = callResult.Item2
                                }
                            });
                        }
                        catch (Exception ex)
                        {
                            Console.Error.WriteLine("[Siemens.McpServer] tool error: " + ex);
                            WriteResponse(new JObject
                            {
                                ["jsonrpc"] = "2.0",
                                ["id"] = id,
                                ["result"] = new JObject
                                {
                                    ["content"] = new JArray
                                    {
                                        new JObject
                                        {
                                            ["type"] = "text",
                                            ["text"] = "工具执行异常：" + ex.Message
                                        }
                                    },
                                    ["isError"] = true
                                }
                            });
                        }
                    }
                    else if (id != null && id.Type != JTokenType.Null)
                    {
                        WriteResponse(new JObject
                        {
                            ["jsonrpc"] = "2.0",
                            ["id"] = id,
                            ["error"] = new JObject
                            {
                                ["code"] = -32601,
                                ["message"] = "Method not found: " + method
                            }
                        });
                    }
                }
            }
        }

        private static void WriteResponse(JObject response)
        {
            Console.Out.WriteLine(response.ToString(Formatting.None));
            Console.Out.Flush();
        }
    }
}
