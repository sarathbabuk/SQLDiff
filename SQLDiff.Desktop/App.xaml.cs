using System.Windows;

namespace SQLDiff.Desktop
{
    public partial class App : Application
    {
        protected override async void OnStartup(StartupEventArgs e)
        {
            if (e.Args.FirstOrDefault() == "--licenses")
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                int result = 1;
                try
                {
                    if (e.Args.Length != 3 || e.Args[1] != "--output") throw new InvalidOperationException("Use --licenses --output NEW_ZIP_FILE.");
                    await using (var output = new System.IO.FileStream(e.Args[2], System.IO.FileMode.CreateNew, System.IO.FileAccess.Write)) await output.WriteAsync(ThirdPartyNotices.Read());
                    result = 0;
                }
                catch { result = 1; }
                Shutdown(result); return;
            }
            if (e.Args.FirstOrDefault() is "--worker" or "--cli")
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                string[] command = e.Args[0] == "--worker" && e.Args.Length == 3 && e.Args[1] == "--job"
                    ? ["worker", "--id", e.Args[2]] : e.Args.Skip(1).SkipWhile(a => a == "migration").ToArray();
                string? outputPath = null;
                int index = Array.IndexOf(command, "--output");
                if (index >= 0 && index + 1 < command.Length) { outputPath = command[index + 1]; command = command.Take(index).Concat(command.Skip(index + 2)).ToArray(); }
                System.IO.TextWriter output = Console.Out;
                System.IO.StreamWriter? file = null;
                int result = 1;
                try
                {
                    if (outputPath != null) output = file = new System.IO.StreamWriter(new System.IO.FileStream(outputPath, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write));
                    result = await SQLDiff.Api.Migrations.MigrationConsole.RunAsync(command, output, output, CancellationToken.None);
                }
                catch { result = 1; }
                finally { if (file != null) await file.DisposeAsync(); }
                Shutdown(result);
                return;
            }
            if (e.Args.Contains("--self-test"))
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                int reportIndex = Array.IndexOf(e.Args, "--report");
                string? report = reportIndex >= 0 && reportIndex + 1 < e.Args.Length ? e.Args[reportIndex + 1] : null;
                Shutdown(await BundleSelfTest.RunAsync(report));
                return;
            }
            base.OnStartup(e);
            MainWindow = new MainWindow();
            MainWindow.Show();
        }
    }
}
