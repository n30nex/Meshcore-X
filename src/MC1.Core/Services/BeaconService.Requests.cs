namespace MC1.Core.Services;

public sealed partial class BeaconService
{
    // Scoped to the caller's region/service. Completed requests never become a second packet
    // cache. Each pane can leave independently and the last departure cancels ongoing IO.
    private sealed class InFlight<TKey, TResult> where TKey : notnull
    {
        private sealed class Entry
        {
            public readonly CancellationTokenSource Stop = new();
            public readonly Lazy<Task<TResult>> Work;
            public int Readers;

            public Entry(Func<CancellationToken, Task<TResult>> fetch) =>
                Work = new(() => fetch(Stop.Token));
        }

        private readonly Dictionary<TKey, Entry> _pending = [];

        public async Task<TResult> ReadAsync(TKey key, Func<CancellationToken, Task<TResult>> fetch,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Entry entry;
            lock (_pending)
            {
                if (!_pending.TryGetValue(key, out entry!) ||
                    (entry.Work.IsValueCreated && entry.Work.Value.IsCompleted))
                    _pending[key] = entry = new Entry(fetch);
                entry.Readers++;
            }
            try
            {
                return await entry.Work.Value.WaitAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                bool last;
                lock (_pending)
                {
                    last = --entry.Readers == 0;
                    if (last && _pending.GetValueOrDefault(key) == entry) _pending.Remove(key);
                }
                if (last)
                {
                    if (entry.Work.IsValueCreated && !entry.Work.Value.IsCompleted)
                    {
                        entry.Stop.Cancel();
                        _ = FinishAsync(entry);
                    }
                    else entry.Stop.Dispose();
                }
            }
        }

        private static async Task FinishAsync(Entry abandoned)
        {
            await ((Task)abandoned.Work.Value).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            abandoned.Stop.Dispose();
        }
    }

    // Read at most the budget plus a single-byte overflow probe. This also covers chunked
    // and decompressed responses, whose Content-Length cannot establish the decoded size.
    private sealed class BoundedJson(Stream input, int limit) : Stream
    {
        private int _remaining = limit;
        private int Check(int count)
        {
            if (count > _remaining) throw new IOException("Response too large.");
            _remaining -= count;
            return count;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            Check(await input.ReadAsync(buffer[..Math.Min(buffer.Length, _remaining + 1)], token).ConfigureAwait(false));

        public override int Read(byte[] buffer, int offset, int count) =>
            Check(input.Read(buffer, offset, Math.Min(count, _remaining + 1)));

        // Lifetime belongs to the HttpResponseMessage.
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
