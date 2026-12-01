using System;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Arsenal
{
    static class Program
    {
        public const string Name = "190x4 Arsenal";
        public static readonly Version Version = Assembly.GetExecutingAssembly().GetName().Version;
        public static readonly string WorkDir = Path.Combine(Path.GetTempPath(), "190x4-Arsenal");

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string c, string t);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int n);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

        [STAThread]
        static void Main()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            // Icons, the catalog and two downloads share one host; the default limit of 2 would queue them.
            ServicePointManager.DefaultConnectionLimit = 8;
            using (var single = new Mutex(false, @"Local\190x4-Arsenal"))
            {
                if (!single.WaitOne(0))
                {
                    var h = FindWindow(null, Name);
                    if (h != IntPtr.Zero) { ShowWindow(h, 9); SetForegroundWindow(h); }
                    return;
                }
                Directory.CreateDirectory(WorkDir);
                Log.Write("start " + Version);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
            }
        }

        public static byte[] Resource(string name)
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            using (var m = new MemoryStream())
            {
                s.CopyTo(m);
                return m.ToArray();
            }
        }
    }

    static class Log
    {
        public static readonly string Path = System.IO.Path.Combine(Program.WorkDir, "arsenal.log");
        static readonly object Gate = new object();

        public static void Write(string line)
        {
            try
            {
                lock (Gate) File.AppendAllText(Path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + line + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception) { }
        }
    }

    static class Http
    {
        static string Agent { get { return "190x4-Arsenal/" + Program.Version.ToString(3); } }

        public static HttpWebRequest Request(string url, int timeoutMs)
        {
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = Agent;
            r.Timeout = timeoutMs;
            r.ReadWriteTimeout = timeoutMs;
            r.AllowAutoRedirect = true;
            return r;
        }

        public static byte[] GetBytes(string url, int timeoutMs)
        {
            var r = Request(url, timeoutMs);
            r.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            using (var resp = r.GetResponse())
            using (var s = resp.GetResponseStream())
            using (var m = new MemoryStream())
            {
                s.CopyTo(m);
                return m.ToArray();
            }
        }
    }
}
