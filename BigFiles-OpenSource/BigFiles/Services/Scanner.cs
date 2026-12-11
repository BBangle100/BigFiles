using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace BigFiles.Services;

public sealed class FoundFile
{
    public string Path = "";
    public long Size;
    public DateTime Used;
}

/// <summary>Фоновый обход диска. Находки складываются в очередь, UI забирает их по таймеру.</summary>
public sealed class BigScanner
{
    public ConcurrentQueue<FoundFile> Results { get; } = new ConcurrentQueue<FoundFile>();
    public volatile bool Cancel;
    public volatile bool Done;
    public long Scanned;
    public string Current = "";

    /// <summary>Пауза: пока Gate сброшен, сканирование стоит на месте.</summary>
    private readonly ManualResetEventSlim _gate = new ManualResetEventSlim(true);
    public bool Paused => !_gate.IsSet;
    public void Pause() => _gate.Reset();
    public void Resume() => _gate.Set();
    public void Stop() { Cancel = true; _gate.Set(); }

    private string[] _ex = Array.Empty<string>();

    /// <summary>Путь в исключениях (сам файл/папка или что-то внутри папки).</summary>
    private bool IsExcluded(string path)
    {
        foreach (var e in _ex)
            if (path.Equals(e, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(e + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public void Run(string root, long minBytes, bool onlyHidden, IEnumerable<string> exclusions = null)
    {
        _ex = exclusions == null
            ? Array.Empty<string>()
            : exclusions.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim().TrimEnd('\\')).ToArray();
        Task.Factory.StartNew(() =>
        {
            try { Walk(new DirectoryInfo(root), minBytes, onlyHidden, false); } catch { }
            Done = true;
        }, TaskCreationOptions.LongRunning);
    }

    private void Walk(DirectoryInfo dir, long min, bool onlyHidden, bool parentHidden)
    {
        _gate.Wait();
        if (Cancel) return;
        if (_ex.Length > 0 && IsExcluded(dir.FullName)) return;
        Current = dir.FullName;

        FileInfo[] files = null;
        try { files = dir.GetFiles(); } catch { }
        if (files != null)
        {
            foreach (var f in files)
            {
                _gate.Wait();
                if (Cancel) return;
                Scanned++;
                try
                {
                    if (f.Length < min) continue;
                    bool hidden = parentHidden || (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
                    if (onlyHidden && !hidden) continue;
                    if (_ex.Length > 0 && IsExcluded(f.FullName)) continue;
                    var lw = f.LastWriteTime;
                    var la = f.LastAccessTime;
                    Results.Enqueue(new FoundFile { Path = f.FullName, Size = f.Length, Used = la > lw ? la : lw });
                }
                catch { }
            }
        }

        DirectoryInfo[] subs = null;
        try { subs = dir.GetDirectories(); } catch { }
        if (subs == null) return;
        foreach (var d in subs)
        {
            if (Cancel) return;
            try
            {
                var a = d.Attributes;
                if ((a & FileAttributes.ReparsePoint) != 0) continue;
                Walk(d, min, onlyHidden, parentHidden || (a & (FileAttributes.Hidden | FileAttributes.System)) != 0);
            }
            catch { }
        }
    }
}
