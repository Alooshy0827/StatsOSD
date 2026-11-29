using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Xml.Linq;
using Microsoft.Win32;

namespace StatsOSD
{
    /// <summary>
    /// 开机自启管理。
    /// 使用最高权限的登录计划任务；兼容旧版本的注册表 Run 项。
    /// </summary>
    internal static class AutoStart
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "StatsOSD";
        private const string TaskName = "StatsOSD";

        public static bool? ReadState(out string error)
        {
            error = null;
            try
            {
                if (ReadRunValue() != null) return true;
            }
            catch (Exception ex) { error = "读取登录启动项失败：" + ex.Message; }
            try
            {
                if (ReadTasks().Exists(task => task.Enabled)) { error = null; return true; }
            }
            catch (Exception ex) { error = "读取计划任务失败：" + ex.GetBaseException().Message; }
            if (error == null) return false;
            App.Log("autostart: " + error);
            return null;
        }

        /// <summary>开启自启，how 返回实际采用的方式描述</summary>
        public static bool Enable(out string how)
        {
            how = "";
            string exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) { how = "无法获取程序路径"; return false; }

            if (CreateTask(exe, out string detail))
            {
                if (!RemoveRunValue())
                {
                    how = "管理员登录计划任务已启用，旧版登录启动项清理失败";
                    return false;
                }
                how = "计划任务 · 登录时以管理员权限启动（免 UAC）";
                return true;
            }

            how = "创建管理员登录计划任务失败：" + detail;
            return false;
        }

        public static bool Disable(out string how)
        {
            try
            {
                bool hasRun = ReadRunValue() != null;
                if (hasRun && !RemoveRunValue()) { how = "未能移除旧版登录启动项"; return false; }
                var tasks = ReadTasks();
                foreach (var task in tasks) WithTaskFolder(folder => Call(folder, "DeleteTask", task.Name, 0));
                how = hasRun || tasks.Count > 0 ? "已移除自启项" : "自启项已关闭";
                return true;
            }
            catch (Exception ex)
            {
                how = "无法检查或移除自启项：" + ex.GetBaseException().Message;
                return false;
            }
        }

        /// <summary>程序路径变化（比如移动了文件夹）时自动修正自启项</summary>
        public static void Sync()
        {
            try
            {
                string exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return;

                string runValue = ReadRunValue();
                if (runValue != null)
                {
                    App.Log("autostart: 迁移旧版 Run 项到管理员登录计划任务 -> " + exe);
                    Enable(out _);
                    return;
                }

                if (!App.IsAdmin()) return;
                foreach (var task in ReadTasks())
                {
                    if (!task.Enabled) continue;
                    string updated = UpdateTaskXml(task.Xml, exe);
                    if (updated != null)
                    {
                        RegisterTask(task.Name, updated, updateOnly: true);
                        App.Log("autostart: 已更新登录计划任务");
                    }
                }
            }
            catch (Exception ex) { App.Log("autostart sync error: " + ex.Message); }
        }

        // ---------- 注册表 Run 项 ----------

        private static string ReadRunValue()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKeyPath))
            {
                return k?.GetValue(ValueName) as string;
            }
        }

        private static bool RemoveRunValue()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (k?.GetValue(ValueName) == null) return true;
                    k.DeleteValue(ValueName, false);
                }
                App.Log("autostart: Run 项已删除");
                return true;
            }
            catch (Exception ex)
            {
                App.Log("autostart: 删 Run 项失败 " + ex.Message);
                return false;
            }
        }

        // ---------- 计划任务 ----------

        private readonly record struct StartupTask(string Name, bool Enabled, string Xml);

        private static List<StartupTask> ReadTasks()
        {
            using var identity = WindowsIdentity.GetCurrent();
            return WithTaskFolder(folder =>
            {
                var result = new List<StartupTask>(2);
                // Older versions used one machine-wide name. Only adopt it for its own account.
                foreach (string name in new[] { UserTaskName(identity), TaskName })
                {
                    object task;
                    try { task = Call(folder, "GetTask", name); }
                    catch (Exception ex) when (ex.GetBaseException().HResult == unchecked((int)0x80070002)) { continue; }
                    try
                    {
                        string xml = (string)task.GetType().InvokeMember("Xml", BindingFlags.GetProperty, null, task, null);
                        if (!BelongsToUser(xml, identity)) continue;
                        bool enabled = (bool)task.GetType().InvokeMember("Enabled", BindingFlags.GetProperty, null, task, null);
                        result.Add(new StartupTask(name, enabled, xml));
                    }
                    finally { Marshal.ReleaseComObject(task); }
                }
                return result;
            });
        }

        private static string UserTaskName(WindowsIdentity identity) => TaskName + "-" + identity.User.Value;

        private static bool BelongsToUser(string xml, WindowsIdentity identity)
        {
            var task = XDocument.Parse(xml).Root;
            XNamespace ns = task.Name.Namespace;
            string principal = (string)task.Element(ns + "Principals")?.Element(ns + "Principal")?.Element(ns + "UserId");
            return string.Equals(principal, identity.User.Value, StringComparison.OrdinalIgnoreCase)
                || string.Equals(principal, identity.Name, StringComparison.OrdinalIgnoreCase);
        }

        private static T WithTaskFolder<T>(Func<object, T> action)
        {
            object service = null, folder = null;
            try
            {
                service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true));
                Call(service, "Connect");
                folder = Call(service, "GetFolder", "\\");
                return action(folder);
            }
            finally
            {
                if (folder != null) Marshal.ReleaseComObject(folder);
                if (service != null) Marshal.ReleaseComObject(service);
            }
        }

        private static object Call(object target, string method, params object[] args) =>
            target.GetType().InvokeMember(method, BindingFlags.InvokeMethod, null, target, args);

        private static string UpdateTaskXml(string xml, string exe)
        {
            var task = XDocument.Parse(xml).Root;
            XNamespace ns = task.Name.Namespace;
            var trigger = task.Element(ns + "Triggers")?.Element(ns + "LogonTrigger");
            var action = task.Element(ns + "Actions")?.Element(ns + "Exec");
            var command = action?.Element(ns + "Command");
            string logon = (string)task.Element(ns + "Principals")?.Element(ns + "Principal")?.Element(ns + "LogonType");
            if (trigger == null || trigger.Parent.Elements().Count() != 1 || command == null || action.Parent.Elements().Count() != 1
                || (logon != null && logon != "InteractiveToken")) return null;
            string previous = command.Value.Trim().Trim('"');
            if (!string.Equals(Path.GetFileName(previous), Path.GetFileName(exe), StringComparison.OrdinalIgnoreCase)) return null;
            bool moved = !string.Equals(previous, exe, StringComparison.OrdinalIgnoreCase);
            if (moved) command.Value = exe;

            // Upgrade the original schtasks defaults together, preserving customized task settings.
            var settings = task.Element(ns + "Settings");
            bool legacy = (bool?)settings?.Element(ns + "DisallowStartIfOnBatteries") == true
                && (bool?)settings.Element(ns + "StopIfGoingOnBatteries") == true
                && (TimeSpan?)settings.Element(ns + "ExecutionTimeLimit") == TimeSpan.FromDays(3);
            if (legacy)
            {
                settings.SetElementValue(ns + "DisallowStartIfOnBatteries", false);
                settings.SetElementValue(ns + "StopIfGoingOnBatteries", false);
                settings.SetElementValue(ns + "ExecutionTimeLimit", "PT0S");
            }
            return moved || legacy ? task.ToString() : null;
        }

        private static bool CreateTask(string exe, out string detail)
        {
            try
            {
                using var user = WindowsIdentity.GetCurrent();
                var existing = ReadTasks();
                string name = existing.Count > 0 ? existing[0].Name : UserTaskName(user);
                RegisterTask(name, LoginTaskXml(exe, user.User.Value), updateOnly: existing.Count > 0);
                App.Log("autostart: 计划任务已创建 -> " + exe);
                detail = null;
                return true;
            }
            catch (Exception ex)
            {
                detail = ex.GetBaseException().Message;
                App.Log("autostart: 创建计划任务失败 " + detail);
                return false;
            }
        }

        private static string LoginTaskXml(string exe, string sid) => $"""
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers><LogonTrigger><UserId>{sid}</UserId></LogonTrigger></Triggers>
              <Principals><Principal id="User"><UserId>{sid}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
              </Settings>
              <Actions Context="User"><Exec><Command>{SecurityElement.Escape(exe)}</Command></Exec></Actions>
            </Task>
            """;

        private static void RegisterTask(string name, string xml, bool updateOnly)
        {
            const int taskCreate = 2, taskUpdate = 4, interactiveToken = 3;
            WithTaskFolder(folder =>
            {
                object registered = Call(folder, "RegisterTask", name, xml, updateOnly ? taskUpdate : taskCreate,
                    null, null, interactiveToken, null);
                return Marshal.ReleaseComObject(registered);
            });
        }
    }
}
