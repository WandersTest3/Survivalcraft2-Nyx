using System;
using System.IO;
using System.Text.Json;
using Engine;
using Game;

namespace Nyx
{
    public class NyxConfig
    {
        public int Port { get; set; } = NyxSession.DefaultPort;
        public string LastAddress { get; set; } = "";
        public string Name { get; set; } = "";
        public bool UseRelay { get; set; } = false;
        public string ServerAddress { get; set; } = "";
        public string AccountName { get; set; } = "";
        public string AccountPassword { get; set; } = "";

        static NyxConfig m_current;

        public static string FilePath => Storage.CombinePaths(ModsManager.DocPath, "nyx_multiplayer.json");

        public static NyxConfig Current => m_current ??= Load();

        static NyxConfig Load()
        {
            try
            {
                if (Storage.FileExists(FilePath))
                {
                    using var stream = Storage.OpenFile(FilePath, OpenFileMode.Read);
                    using var reader = new StreamReader(stream);
                    var cfg = JsonSerializer.Deserialize<NyxConfig>(reader.ReadToEnd());
                    if (cfg != null)
                    {
                        if (cfg.Port <= 0 || cfg.Port > 65535) cfg.Port = NyxSession.DefaultPort;
                        return cfg;
                    }
                }
            }
            catch (Exception e)
            {
                Log.Warning("Nyx: falha ao ler a configuração: " + e.Message);
            }
            return new NyxConfig();
        }

        public void Save()
        {
            try
            {
                using var stream = Storage.OpenFile(FilePath, OpenFileMode.Create);
                using var writer = new StreamWriter(stream);
                writer.Write(JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception e)
            {
                Log.Warning("Nyx: falha ao salvar a configuração: " + e.Message);
            }
        }
    }
}
