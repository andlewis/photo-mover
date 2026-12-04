using System.Text;
using PhotoMover;
using Spectre.Console;

// Without this, Windows writes box-drawing characters and non-ASCII file names in a legacy code page.
Console.OutputEncoding = Encoding.UTF8;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    if (cancellation.IsCancellationRequested)
    {
        return; // A second Ctrl+C means "now": let the runtime end the process.
    }

    // Stop between files rather than in the middle of one.
    e.Cancel = true;
    cancellation.Cancel();
};

return await Cli.RunAsync(args, AnsiConsole.Console, Journal.DefaultDirectory, cancellation.Token);
