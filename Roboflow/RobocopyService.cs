using System.Diagnostics;

namespace Roboflow;

public sealed class RobocopyService
{
    public async Task<int> CopyAsync(
        TransferItem item,
        string destinationRoot,
        int threads,
        Action<string> output,
        CancellationToken cancellationToken)
    {
        string sourceDirectory;
        string destinationDirectory;
        string? fileFilter = null;
        var options = new List<string>();

        if (item.IsDirectory)
        {
            sourceDirectory = item.Path;
            var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(item.Path));
            if (string.IsNullOrWhiteSpace(folderName))
                folderName = new DirectoryInfo(item.Path).Name;
            destinationDirectory = Path.Combine(destinationRoot, folderName);
            options.Add("/E");
        }
        else
        {
            sourceDirectory = Path.GetDirectoryName(item.Path)
                ?? throw new InvalidOperationException("The file has no parent directory.");
            destinationDirectory = destinationRoot;
            fileFilter = Path.GetFileName(item.Path);
        }

        options.AddRange([
            "/Z",
            $"/MT:{Math.Clamp(threads, 1, 128)}",
            "/R:2",
            "/W:2",
            "/COPY:DAT",
            "/DCOPY:DAT",
            "/XJ",
            "/SL",
            "/ETA"
        ]);

        Directory.CreateDirectory(destinationDirectory);
        var robocopyPath = Path.Combine(Environment.SystemDirectory, "robocopy.exe");
        if (!File.Exists(robocopyPath))
            throw new FileNotFoundException("Microsoft Robocopy could not be found.", robocopyPath);

        var startInfo = new ProcessStartInfo
        {
            FileName = robocopyPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        // Robocopy syntax: source destination [file filter] [options]
        startInfo.ArgumentList.Add(sourceDirectory);
        startInfo.ArgumentList.Add(destinationDirectory);
        if (!string.IsNullOrWhiteSpace(fileFilter))
            startInfo.ArgumentList.Add(fileFilter);
        foreach (var option in options)
            startInfo.ArgumentList.Add(option);

        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        if (!process.Start())
            throw new InvalidOperationException("Robocopy could not be started.");

        // Keep draining both pipes until EOF, including during cancellation. This
        // prevents a full redirected pipe from blocking process shutdown.
        var stdoutTask = PumpAsync(process.StandardOutput, output);
        var stderrTask = PumpAsync(process.StandardError, output);

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            Exception? killError = null;
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { /* The process exited between the check and Kill. */ }
            catch (System.ComponentModel.Win32Exception ex)
            {
                killError = ex;
            }

            await process.WaitForExitAsync();
            await Task.WhenAll(stdoutTask, stderrTask);
            if (killError is not null)
                throw new InvalidOperationException("Cancellation was requested, but Robocopy could not be stopped.", killError);
            throw;
        }

        await Task.WhenAll(stdoutTask, stderrTask);
        return process.ExitCode;
    }

    private static async Task PumpAsync(
        StreamReader reader,
        Action<string> output)
    {
        while (true)
        {
            var line = await reader.ReadLineAsync();
            if (line is null)
                break;
            if (!string.IsNullOrWhiteSpace(line))
                output(line);
        }
    }
}
