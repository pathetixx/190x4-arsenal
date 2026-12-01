using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Arsenal
{
    enum RowState { Idle, Queued, Downloading, Verifying, Ready, Installing, Waiting, Done, Failed, Skipped }

    // A catalog program as the window shows it. The runner writes State/Percent/Status from worker
    // threads; the window only reads them on its repaint timer.
    sealed class Row
    {
        public App App;
        public bool Checked;
        public string Installed;
        public Image Icon;
        public RectangleF Rect;
        public volatile RowState State;
        public volatile int Percent;
        public volatile string Status = "";
    }

    static class Runner
    {
        public static volatile bool Cancel;
        static readonly string Downloads = Path.Combine(Program.WorkDir, "downloads");

        // Downloads go two at a time in list order; installs go strictly one by one in the same order,
        // so silent installers run first and the ones with their own window open at the end.
        public static async Task Run(List<Row> jobs, Catalog catalog)
        {
            try { if (Directory.Exists(Downloads)) Directory.Delete(Downloads, true); } catch (Exception) { }
            Directory.CreateDirectory(Downloads);
            foreach (var r in jobs) Set(r, RowState.Queued, "В очереди");
            // Two download workers take rows strictly in list order. Continuations run asynchronously,
            // so an install never blocks the worker that finished its download.
            var queue = new ConcurrentQueue<Row>(jobs);
            var files = jobs.ToDictionary(r => r, r => new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously));
            for (var i = 0; i < 2; i++)
                new Thread(() =>
                {
                    Row next;
                    while (queue.TryDequeue(out next))
                    {
                        try { files[next].SetResult(Fetch(next)); }
                        catch (Exception e) { files[next].SetException(e); }
                    }
                }) { IsBackground = true, Name = "download" }.Start();
            var installed = new HashSet<string>();
            foreach (var r in jobs)
            {
                if (Cancel) break;
                string file;
                try { file = await files[r].Task.ConfigureAwait(false); }
                catch (Exception e) { Fail(r, e); continue; }
                var missing = r.App.Requires
                    .Select(id => catalog.Find(id))
                    .Where(dep => dep != null && !installed.Contains(dep.Id) && Detect.Version(dep) == null)
                    .Select(dep => dep.Name).ToList();
                if (missing.Count > 0)
                {
                    Set(r, RowState.Skipped, "Сначала нужен " + string.Join(", ", missing));
                    continue;
                }
                try
                {
                    Install(r, file);
                    installed.Add(r.App.Id);
                }
                catch (Exception e) { Fail(r, e); }
                finally { TryDelete(file); }
            }
            foreach (var r in jobs.Where(j => j.State == RowState.Queued || j.State == RowState.Ready || j.State == RowState.Downloading))
                Set(r, RowState.Skipped, "Остановлено");
        }

        static string Fetch(Row r)
        {
            var app = r.App;
            var dir = Path.Combine(Downloads, app.Id);
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, app.FileName);
            Exception last = null;
            foreach (var url in app.Urls)
            {
                if (Cancel) throw new OperationCanceledException();
                try
                {
                    r.Percent = 0;
                    Set(r, RowState.Downloading, "Скачиваю");
                    Download(url, file, app.Size, r);
                    Set(r, RowState.Verifying, "Проверяю файл");
                    Verify(app, file);
                    Set(r, RowState.Ready, "Скачано, жду очереди");
                    Log.Write(app.Id + ": downloaded from " + url);
                    return file;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e)
                {
                    last = e;
                    Log.Write(app.Id + ": " + url + ": " + e.Message);
                    TryDelete(file);
                }
            }
            throw new IOException("не скачалось" + (last != null ? ": " + last.Message : ""));
        }

        static void Download(string url, string file, long expected, Row r)
        {
            var req = Http.Request(url, 30000);
            req.AutomaticDecompression = DecompressionMethods.None;
            using (var resp = req.GetResponse())
            using (var s = resp.GetResponseStream())
            using (var f = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                var total = resp.ContentLength > 0 ? resp.ContentLength : expected;
                var buf = new byte[1 << 16];
                long done = 0;
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    if (Cancel) throw new OperationCanceledException();
                    f.Write(buf, 0, n);
                    done += n;
                    if (total > 0) r.Percent = (int)Math.Min(100, done * 100 / total);
                }
            }
        }

        // Our installers are checked by the catalog's SHA-256; third-party ones by their Authenticode publisher,
        // because their official links serve whatever version is current.
        static void Verify(App app, string file)
        {
            if (!string.IsNullOrEmpty(app.Publisher))
            {
                var signer = Trust.Signer(file);
                if (signer == null) throw new InvalidDataException("у файла нет действительной подписи");
                if (signer.IndexOf(app.Publisher, StringComparison.OrdinalIgnoreCase) < 0)
                    throw new InvalidDataException("файл подписан не тем издателем: " + signer);
                return;
            }
            if (string.IsNullOrEmpty(app.Sha256)) throw new InvalidDataException("в каталоге нет контрольной суммы");
            string hex;
            using (var sha = SHA256.Create())
            using (var f = File.OpenRead(file))
                hex = BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "");
            if (!string.Equals(hex, app.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("контрольная сумма не совпала");
        }

        static void Install(Row r, string file)
        {
            var app = r.App;
            Set(r, RowState.Installing, app.Window ? "Открыто окно установки" : "Устанавливаю");
            Log.Write(app.Id + ": run " + app.FileName + " " + app.Args);
            int code;
            try
            {
                // Shell start lets an installer with an admin manifest (Steam) ask for elevation itself.
                using (var p = Process.Start(new ProcessStartInfo(file, app.Args) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(file) }))
                {
                    if (p == null) throw new InvalidOperationException("установщик не запустился");
                    p.WaitForExit();
                    code = p.ExitCode;
                }
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223)
            {
                throw new InvalidOperationException("Windows не получила разрешение");
            }
            var version = Detect.Version(app);
            Log.Write(app.Id + ": exit " + code + ", detected " + (version ?? "nothing"));
            if (version == null && code != 0)
                throw new InvalidOperationException(app.Window ? "установка не завершена" : "установщик вернул код " + code);
            if (app.Wait != null && !WaitFor(r))
            {
                Set(r, RowState.Done, "Установлено, но ещё не готово");
                return;
            }
            Set(r, RowState.Done, string.IsNullOrEmpty(version) ? "Готово" : "Готово · " + version);
        }

        // Some programs finish setting up after their first start (Discord pulls its modules); the next
        // program in the list may depend on that, so wait for the marker path.
        static bool WaitFor(Row r)
        {
            var w = r.App.Wait;
            Set(r, RowState.Waiting, w.Status);
            var until = DateTime.UtcNow.AddSeconds(w.Seconds);
            while (!Cancel && DateTime.UtcNow < until)
            {
                if (Detect.PathExists(w.Path)) return true;
                Thread.Sleep(2000);
            }
            Log.Write(r.App.Id + ": wait timed out for " + w.Path);
            return false;
        }

        static void Fail(Row r, Exception e)
        {
            Log.Write(r.App.Id + ": failed: " + e);
            var msg = e is OperationCanceledException ? "Остановлено" : e.Message;
            if (msg.Length > 0) msg = char.ToUpper(msg[0]) + msg.Substring(1);
            Set(r, e is OperationCanceledException ? RowState.Skipped : RowState.Failed, msg);
        }

        static void Set(Row r, RowState s, string status)
        {
            r.Status = status;
            r.State = s;
        }

        static void TryDelete(string file)
        {
            try { if (File.Exists(file)) File.Delete(file); } catch (Exception) { }
        }
    }
}
