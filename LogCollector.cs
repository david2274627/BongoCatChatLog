// 收集 log：只複製，不修改原檔，也不上傳。
// - 啟動時把遊戲的 Player-prev.log 存一份到 BepInEx/logs/game/（遊戲只保留兩份，舊的會被覆蓋）
// - Debug 面板「收集所有 log」：把相關檔案複製到 BepInEx/logs/collect_<時間>/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx;
using UnityEngine;

namespace BongoCatChatLog
{
    internal static class LogCollector
    {
        private const int MaxArchivedPlayerLogs = 20;

        private static string LogsDir => Path.Combine(Paths.BepInExRootPath, "logs");

        // 遊戲的 Player.log 所在資料夾（%USERPROFILE%\AppData\LocalLow\<公司>\<遊戲>）
        public static string GameLogDir
        {
            get
            {
                try
                {
                    var p = Application.persistentDataPath;
                    if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) return p;
                }
                catch { }
                return Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE") ?? "", @"AppData\LocalLow\Irox Games\BongoCat");
            }
        }

        // 遊戲和 BepInEx 正在寫的檔案也要能複製，所以用共用讀取開檔
        private static void CopyShared(string src, string dst)
        {
            using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var output = new FileStream(dst, FileMode.Create, FileAccess.Write))
                input.CopyTo(output);
        }

        public static void ArchivePreviousPlayerLog()
        {
            try
            {
                var src = Path.Combine(GameLogDir, "Player-prev.log");
                if (!File.Exists(src)) return;
                var dir = Path.Combine(LogsDir, "game");
                Directory.CreateDirectory(dir);
                var dst = Path.Combine(dir, $"Player_{File.GetLastWriteTime(src):yyyyMMdd_HHmmss}.log");
                if (File.Exists(dst)) return;
                CopyShared(src, dst);
                DebugLog.Write("INFO", $"已保存上一次的 Player-prev.log → {dst}");

                var files = Directory.GetFiles(dir, "Player_*.log").OrderBy(f => f, StringComparer.Ordinal).ToList();
                while (files.Count > MaxArchivedPlayerLogs)
                {
                    File.Delete(files[0]);
                    files.RemoveAt(0);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"保存 Player-prev.log 失敗: {e.Message}");
                DebugLog.Error($"保存 Player-prev.log 失敗: {e.Message}");
            }
        }

        // 回傳給 Debug 面板顯示的結果文字
        public static string CollectAll(string diagnostics, string configPath)
        {
            try
            {
                var dir = Path.Combine(LogsDir, $"collect_{DateTime.Now:yyyyMMdd_HHmmss}");
                Directory.CreateDirectory(dir);
                var copied = new List<string>();
                var missing = new List<string>();
                var sources = new[]
                {
                    Path.Combine(GameLogDir, "Player.log"),
                    Path.Combine(GameLogDir, "Player-prev.log"),
                    Path.Combine(Paths.BepInExRootPath, "LogOutput.log"),
                    DebugLog.CurrentPath,
                    Path.Combine(LogsDir, $"ChatHistory_{DateTime.Now:yyyyMMdd}.txt"),
                    configPath,
                };
                foreach (var src in sources)
                {
                    var name = Path.GetFileName(src);
                    try
                    {
                        if (!File.Exists(src)) { missing.Add(name); continue; }
                        CopyShared(src, Path.Combine(dir, name));
                        copied.Add(name);
                    }
                    catch (Exception e) { missing.Add($"{name}（{e.GetType().Name}）"); }
                }
                File.WriteAllText(Path.Combine(dir, "diagnostics.txt"), diagnostics ?? "", new UTF8Encoding(false));
                copied.Add("diagnostics.txt");

                string result = $"已複製 {copied.Count} 個檔案到：\n{dir}" +
                                (missing.Count > 0 ? $"\n沒有複製：{string.Join("、", missing.ToArray())}" : "");
                DebugLog.Write("INFO", $"收集 log → {dir}；已複製：{string.Join(", ", copied.ToArray())}" +
                                       (missing.Count > 0 ? $"；沒有複製：{string.Join(", ", missing.ToArray())}" : ""));
                return result;
            }
            catch (Exception e)
            {
                DebugLog.Error($"收集 log 失敗: {e}");
                return "收集 log 失敗: " + e.Message;
            }
        }
    }
}
