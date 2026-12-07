using System.Text;
using DbViewer.Core;
using DbViewer.UI;

namespace DbViewer;

static class Program
{
    /// <summary>The main entry point for the application.</summary>
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            Console.OutputEncoding = Encoding.UTF8;
            return SelfTest.RunAsync().GetAwaiter().GetResult();
        }

        if (args.Any(a => a.Equals("--uitest", StringComparison.OrdinalIgnoreCase)))
        {
            Console.OutputEncoding = Encoding.UTF8;
            return UiSmokeTest.Run();
        }

        ApplicationConfiguration.Initialize();
        Application.ThreadException += (_, e) =>
            MessageBox.Show(e.Exception.Message, "未处理的错误", MessageBoxButtons.OK, MessageBoxIcon.Error);

        // "DbViewer.exe my.db" opens that file directly
        var initialFile = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
        Application.Run(new MainForm(initialFile));
        return 0;
    }
}
