using System;
using System.Collections.Generic;
using System.IO;

namespace SonarPlugin.Utility
{
    // 本檔契約（艦隊範本 config-load-safety）：讀壞的原檔在被覆寫之前先複製成 <檔名>.bad-<時間>；
    // 既有備份永不覆寫（CreateNew）；同內容的備份只留一份；永不擲例外。
    // 備份沒成的原檔記在 Owed：寫回前一律先過 EnsureBackup，補不成就不寫。
    internal static class ConfigFileSafety
    {
        // 備份失敗、還欠一份的原檔（值＝當時的 log）。
        private static readonly Dictionary<string, Action<string>> Owed = new(StringComparer.OrdinalIgnoreCase);

        // 回 false＝原檔還沒保住，這次不可覆寫；失敗原因在第一次備份失敗時記過，這裡不再記，免得每次存檔都一行。
        public static bool EnsureBackup(string path)
        {
            Action<string>? log;
            lock (Owed)
            {
                if (!Owed.TryGetValue(path, out log)) return true;
            }

            string? line = null;
            if (File.Exists(path) && BackupUnreadable(path, "先前沒有完整讀進來", "這次存檔會用目前的值整份覆寫原檔，之後恢復正常存檔。", m => line = m) is null)
                return false;
            lock (Owed) Owed.Remove(path);
            if (line is not null) log(line);
            return true;
        }

        // 回傳這份內容的備份檔名（含「早已備份過」的那一份）；失敗回 null。
        public static string? BackupUnreadable(string path, string reason, string consequence, Action<string> log, Func<DateTime>? now = null)
        {
            var name = Path.GetFileName(path);
            try
            {
                var original = File.ReadAllBytes(path);
                var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
                foreach (var old in new DirectoryInfo(dir).EnumerateFiles(name + ".bad-*"))
                {
                    if (old.Length == original.Length && File.ReadAllBytes(old.FullName).AsSpan().SequenceEqual(original))
                    {
                        log($"[設定] {name}：{reason}；相同內容已備份過（{old.FullName}），這次不再另存。{consequence}");
                        return old.Name;
                    }
                }

                var backup = Path.Combine(dir, $"{name}.bad-{(now ?? (() => DateTime.Now))():yyyyMMdd-HHmmss-fff}");
                using (var fs = new FileStream(backup, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    fs.Write(original);
                log($"[設定] {name}：{reason}；原檔已備份為 {backup}。{consequence}");
                return Path.GetFileName(backup);
            }
            catch (Exception e)
            {
                log($"[設定] {name}：{reason}；備份原檔失敗（{e.GetType().Name}: {e.Message}）。這次先用預設值、不寫檔；之後每次存檔前會再試一次備份，備份不成就不覆寫 {name}。");
                lock (Owed) Owed.TryAdd(path, log);
                return null;
            }
        }
    }
}
