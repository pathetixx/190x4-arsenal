using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace Arsenal
{
    sealed class WaitSpec
    {
        public string Path, Status;
        public int Seconds;
    }

    // One program from the catalog. The server fills versions, sizes, checksums and mirror links.
    sealed class App
    {
        public string Id, Name, Group, Description, Mode, Args, Publisher, Sha256, Version, IconUrl, DetectName, DetectFile, FileName;
        public long Size;
        public List<string> Urls = new List<string>();
        public List<string> Requires = new List<string>();
        public WaitSpec Wait;
        public bool Window { get { return Mode == "window"; } }
    }

    sealed class Catalog
    {
        static readonly string[] Sources =
        {
            "https://direct.190x4.pw/arsenal/catalog.json",
            "https://github.com/pathetixx/190x4-arsenal/releases/download/catalog/catalog.json"
        };

        public List<App> Apps = new List<App>();

        public App Find(string id) { return Apps.FirstOrDefault(a => a.Id == id); }

        public static Catalog Load()
        {
            Exception last = null;
            foreach (var src in Sources)
            {
                try
                {
                    var c = Parse(Encoding.UTF8.GetString(Http.GetBytes(src, 20000)));
                    if (c.Apps.Count > 0) return c;
                    throw new InvalidDataException("пустой список");
                }
                catch (Exception e) { last = e; Log.Write("catalog " + src + ": " + e.Message); }
            }
            throw new IOException("список программ недоступен", last);
        }

        static Catalog Parse(string json)
        {
            var root = new JavaScriptSerializer { MaxJsonLength = 8 << 20 }.Deserialize<Dictionary<string, object>>(json);
            var c = new Catalog();
            foreach (var o in Items(root, "apps"))
            {
                var d = o as Dictionary<string, object>;
                if (d == null) continue;
                var a = new App
                {
                    Id = Str(d, "id"),
                    Name = Str(d, "name"),
                    Group = Str(d, "group") ?? "",
                    Description = Str(d, "description") ?? "",
                    Mode = Str(d, "mode") ?? "silent",
                    Args = Str(d, "args") ?? "",
                    Publisher = Str(d, "publisher"),
                    Sha256 = Str(d, "sha256"),
                    Version = Str(d, "version") ?? "",
                    IconUrl = Str(d, "icon"),
                    Size = Num(d, "size")
                };
                a.Urls.AddRange(Items(d, "urls").OfType<string>().Where(u => u.StartsWith("https://", StringComparison.OrdinalIgnoreCase)));
                a.Requires.AddRange(Items(d, "requires").OfType<string>());
                var detect = Obj(d, "detect");
                if (detect != null) { a.DetectName = Str(detect, "uninstall"); a.DetectFile = Str(detect, "file"); }
                var wait = Obj(d, "wait");
                if (wait != null && Str(wait, "path") != null)
                    a.Wait = new WaitSpec { Path = Str(wait, "path"), Status = Str(wait, "status") ?? "Жду", Seconds = (int)Math.Max(10, Num(wait, "seconds")) };
                if (string.IsNullOrEmpty(a.Id) || string.IsNullOrEmpty(a.Name) || a.Urls.Count == 0) continue;
                a.FileName = FileName(a);
                c.Apps.Add(a);
            }
            return c;
        }

        // Local name of the downloaded installer: the mirror's file name, always an .exe.
        static string FileName(App a)
        {
            var name = "";
            try { name = Path.GetFileName(new Uri(a.Urls[0]).AbsolutePath); } catch (UriFormatException) { }
            if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) name = a.Id + ".exe";
            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name += ".exe";
            return name;
        }

        static string Str(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) ? v as string : null; }
        static Dictionary<string, object> Obj(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) ? v as Dictionary<string, object> : null; }

        static long Num(Dictionary<string, object> d, string k)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null || v is string) return 0;
            try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); } catch (Exception) { return 0; }
        }

        static IEnumerable<object> Items(Dictionary<string, object> d, string k)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null || v is string || v is Dictionary<string, object>) return Enumerable.Empty<object>();
            var e = v as IEnumerable;
            return e == null ? Enumerable.Empty<object>() : e.Cast<object>();
        }
    }
}
