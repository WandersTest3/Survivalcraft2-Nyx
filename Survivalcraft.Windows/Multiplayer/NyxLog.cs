using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Engine;
using Game;

namespace Nyx
{
    public static class NyxLog
    {
        const int MaxLines = 3000;
        const int ClipboardLines = 350;
        static readonly object m_lock = new object();
        static readonly List<string> m_lines = new List<string>();
        static string m_path;
        static bool m_started;

        public static string FilePath
        {
            get
            {
                if (m_path == null)
                {
                    try { m_path = Storage.CombinePaths(ModsManager.DocPath, "nyx_log.txt"); }
                    catch { m_path = string.Empty; }
                }
                return m_path;
            }
        }

        static void Start()
        {
            if (m_started) return;
            m_started = true;
            try
            {
                string path = FilePath;
                if (!string.IsNullOrEmpty(path))
                {
                    string previous = path.Replace("nyx_log.txt", "nyx_log_anterior.txt");
                    if (File.Exists(path)) File.Copy(path, previous, true);
                    File.WriteAllText(path, string.Empty);
                }
            }
            catch
            {
            }
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Add("EXCEÇÃO NÃO TRATADA: " + e.ExceptionObject);
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, e) => Add("EXCEÇÃO DE TAREFA: " + e.Exception);
        }

        public static void Add(string text)
        {
            string line = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " [" + System.Threading.Thread.CurrentThread.ManagedThreadId.ToString(CultureInfo.InvariantCulture) + "] " + text;
            lock (m_lock)
            {
                Start();
                m_lines.Add(line);
                if (m_lines.Count > MaxLines) m_lines.RemoveRange(0, m_lines.Count - MaxLines);
                try
                {
                    string path = FilePath;
                    if (!string.IsNullOrEmpty(path))
                    {
                        if (new FileInfo(path).Length > 2 * 1024 * 1024) File.WriteAllText(path, string.Empty);
                        File.AppendAllText(path, line + "\n");
                    }
                }
                catch
                {
                }
            }
        }

        public static void Add(string text, Exception e)
        {
            Add(text + ": " + e.GetType().Name + ": " + e.Message + (e.InnerException != null ? " / " + e.InnerException.GetType().Name + ": " + e.InnerException.Message : ""));
        }

        public static string Dump(int lines)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Nyx multiplayer log");
            sb.AppendLine("Sistema: " + Environment.OSVersion + " | CPUs: " + Environment.ProcessorCount + " | 64bit: " + Environment.Is64BitProcess);
            try
            {
                var cfg = NyxConfig.Current;
                sb.AppendLine("Config: porta=" + cfg.Port + " relay=" + cfg.UseRelay + " servidor=" + cfg.ServerAddress + " conta=" + cfg.AccountName);
            }
            catch
            {
            }
            lock (m_lock)
            {
                int start = Math.Max(0, m_lines.Count - lines);
                for (int i = start; i < m_lines.Count; i++) sb.AppendLine(m_lines[i]);
            }
            return sb.ToString();
        }

        public static bool CopyToClipboard()
        {
            try
            {
                ClipboardManager.ClipboardString = Dump(ClipboardLines);
                return true;
            }
            catch (Exception e)
            {
                Add("falha ao copiar log", e);
                return false;
            }
        }
    }
}
