using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Siemens.McpServer
{
    /// <summary>
    /// 运行时动态探测并加载 TIA Portal Openness（优先 V20，向下兼容 V19/V18/V17/V16），
    /// 同时注册 AssemblyResolve，使工程无需编译期硬引用 Siemens.Engineering.dll。
    /// </summary>
    internal static class OpennessLoader
    {
        private static readonly object SyncLock = new object();
        private static bool _initialized;
        private static bool _resolverRegistered;

        public static bool IsAvailable => EngineeringAssembly != null;
        public static Assembly EngineeringAssembly { get; private set; }
        public static string DllPath { get; private set; } = string.Empty;
        public static string DetectedVersion { get; private set; } = string.Empty;
        public static string LoadError { get; private set; } = string.Empty;

        public static void EnsureLoaded()
        {
            if (_initialized)
                return;

            lock (SyncLock)
            {
                if (_initialized)
                    return;
                _initialized = true;

                var found = DiscoverOpennessDll();
                if (found == null)
                {
                    LoadError = "未在本机检测到 Siemens.Engineering.dll（已检查环境变量 TIA_OPENNESS_DLL、注册表与常见 TIA V20~V16 安装目录）。";
                    return;
                }

                DllPath = found.Item1;
                DetectedVersion = found.Item2;
                var apiDir = Path.GetDirectoryName(DllPath);

                if (!_resolverRegistered)
                {
                    _resolverRegistered = true;
                    AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
                    {
                        try
                        {
                            var asmName = new AssemblyName(args.Name).Name;
                            if (string.IsNullOrWhiteSpace(asmName))
                                return null;

                            if (string.Equals(asmName, "Siemens.Engineering", StringComparison.OrdinalIgnoreCase) &&
                                EngineeringAssembly != null)
                            {
                                return EngineeringAssembly;
                            }

                            if (!string.IsNullOrEmpty(apiDir))
                            {
                                var candidate = Path.Combine(apiDir, asmName + ".dll");
                                if (File.Exists(candidate))
                                {
                                    return Assembly.LoadFrom(candidate);
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Console.Error.WriteLine("[OpennessLoader] AssemblyResolve error: " + ex.Message);
                        }
                        return null;
                    };
                }

                try
                {
                    EngineeringAssembly = Assembly.LoadFrom(DllPath);
                    LoadError = string.Empty;
                    Console.Error.WriteLine($"[OpennessLoader] Loaded {DllPath} ({DetectedVersion})");
                }
                catch (Exception ex)
                {
                    EngineeringAssembly = null;
                    LoadError = $"加载 {DllPath} 失败：{ex.Message}";
                    Console.Error.WriteLine("[OpennessLoader] " + LoadError);
                }
            }
        }

        public static Type GetTypeRequired(string fullName)
        {
            EnsureLoaded();
            if (EngineeringAssembly == null)
                throw new InvalidOperationException(LoadError);

            var type = EngineeringAssembly.GetType(fullName, throwOnError: false);
            if (type == null)
                throw new InvalidOperationException($"在 Siemens.Engineering.dll 中未找到类型：{fullName}");
            return type;
        }

        public static object GetEngineeringService(object target, string serviceTypeFullName)
        {
            if (target == null || EngineeringAssembly == null)
                return null;

            var serviceType = EngineeringAssembly.GetType(serviceTypeFullName, throwOnError: false);
            if (serviceType == null)
                return null;

            var method = target.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m =>
                    m.Name == "GetService" &&
                    m.IsGenericMethodDefinition &&
                    m.GetParameters().Length == 0);

            if (method == null)
                return null;

            return method.MakeGenericMethod(serviceType).Invoke(target, null);
        }

        private static Tuple<string, string> DiscoverOpennessDll()
        {
            // 1. 优先支持环境变量手动指定
            var envDll = Environment.GetEnvironmentVariable("TIA_OPENNESS_DLL");
            if (!string.IsNullOrWhiteSpace(envDll) && File.Exists(envDll.Trim()))
            {
                return Tuple.Create(envDll.Trim(), "ENV:TIA_OPENNESS_DLL");
            }

            // 2. 读取 Windows 注册表（优先高版本，例如 20.0 > 19.0 > 18.0）
            var regFound = DiscoverFromRegistry();
            if (regFound != null)
                return regFound;

            // 3. 回退扫描常见安装目录（优先 V20）
            string[] versions = { "20", "19", "18", "17", "16" };
            string[] roots =
            {
                @"C:\Program Files\Siemens\Automation",
                @"D:\Program Files\Siemens\Automation",
                @"E:\Program Files\Siemens\Automation"
            };

            foreach (var ver in versions)
            {
                foreach (var root in roots)
                {
                    string[] candidates =
                    {
                        Path.Combine(root, $"Portal V{ver}", "PublicAPI", $"V{ver}", "Siemens.Engineering.dll"),
                        Path.Combine(root, $"Portal V{ver}", "PublicAPI", $"V{ver}.0", "Siemens.Engineering.dll")
                    };
                    foreach (var path in candidates)
                    {
                        if (File.Exists(path))
                            return Tuple.Create(path, "V" + ver);
                    }
                }
            }

            return null;
        }

        private static Tuple<string, string> DiscoverFromRegistry()
        {
            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var opennessKey = baseKey.OpenSubKey(@"SOFTWARE\Siemens\Automation\Openness"))
                {
                    if (opennessKey == null)
                        return null;

                    var versionNames = opennessKey.GetSubKeyNames()
                        .OrderByDescending(ParseVersionKey)
                        .ToList();

                    foreach (var verName in versionNames)
                    {
                        using (var verKey = opennessKey.OpenSubKey(verName + @"\PublicAPI"))
                        {
                            if (verKey == null)
                                continue;

                            var apiVersions = verKey.GetSubKeyNames()
                                .OrderByDescending(ParseVersionKey)
                                .ToList();

                            foreach (var apiVer in apiVersions)
                            {
                                using (var apiKey = verKey.OpenSubKey(apiVer))
                                {
                                    var dll = apiKey?.GetValue("Siemens.Engineering") as string;
                                    if (!string.IsNullOrWhiteSpace(dll) && File.Exists(dll))
                                    {
                                        return Tuple.Create(dll, $"V{verName} (API {apiVer})");
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[OpennessLoader] Registry probe warning: " + ex.Message);
            }

            return null;
        }

        private static Version ParseVersionKey(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return new Version(0, 0);

            var cleaned = raw.Trim().TrimStart('V', 'v');
            if (Version.TryParse(cleaned, out var parsed))
                return parsed;
            if (int.TryParse(cleaned, out var major))
                return new Version(major, 0);
            return new Version(0, 0);
        }
    }
}
