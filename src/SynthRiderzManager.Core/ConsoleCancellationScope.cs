using System;
using System.Threading;

// Avoid annoying warnings in Unity
#nullable enable

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Turns the first Ctrl+C into cooperative cancellation. A second Ctrl+C
    /// keeps the default behavior and terminates the process.
    /// </summary>
    public sealed class ConsoleCancellationScope : IDisposable
    {
        private readonly CancellationTokenSource _source = new();
        private readonly ConsoleCancelEventHandler _handler;

        private ConsoleCancellationScope()
        {
            _handler = OnCancelKeyPress;
            Console.CancelKeyPress += _handler;
        }

        public CancellationToken Token => _source.Token;

        public static ConsoleCancellationScope Create() => new();

        private void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs args)
        {
            if (_source.IsCancellationRequested)
            {
                return;
            }

            args.Cancel = true;
            _source.Cancel();
        }

        public void Dispose()
        {
            Console.CancelKeyPress -= _handler;
            _source.Dispose();
        }
    }
}
