using System.Diagnostics;
using Musx.RecordingPilot;

if (args.Length is < 1 or > 2 || (args.Length == 2 && args[1] != "--export-wav"))
{
    Console.Error.WriteLine("Musx.RecordingPilot <output-directory> [--export-wav]");
    return 2;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

try
{
    var directory = Directory.CreateDirectory(args[0]);
    var export = args.Length == 2 ? directory.CreateSubdirectory("samples").FullName : null;
    var timer = Stopwatch.StartNew();
    var experiment = new Experiment(export);
    var results = await experiment.RunAsync(Example.Load(), cancellation.Token);
    await Report.SaveAsync(directory.FullName, results, cancellation.Token);
    experiment.PrintCost();
    Console.WriteLine($"TotalMs={timer.ElapsedMilliseconds}");
    return 0;
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    Console.Error.WriteLine("Прогон отменён пользователем.");
    return 130;
}
catch (System.ComponentModel.Win32Exception)
{
    Console.Error.WriteLine("Проверьте пути к fpcalc и FFmpeg в MUSX_PILOT_FPCALC и MUSX_PILOT_FFMPEG.");
    return 1;
}
catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException)
{
    Console.Error.WriteLine($"Не удалось завершить пилот. {ex.Message}");
    return 1;
}
