namespace VoxelBench;

internal static class A6
{
    internal record Edit(string Name, Trace.Step[] Writes);

    internal static Edit[] Terrain(int edge, bool mask)
    {
        int layer = edge * edge, cells = layer * edge, mid = edge / 2;
        Trace.Step Set(int i, uint value) => new(i, true, mask && value != 0 ? 1u : value);
        var crater = new List<Trace.Step>();
        for (int z = 0; z < edge; z++)
        for (int y = 0; y < edge; y++)
        for (int x = 0; x < edge; x++)
            if (x*x + (y-mid)*(y-mid) + (z-mid)*(z-mid) <= mid*mid/4)
                crater.Add(Set(x + edge*y + layer*z, 0));
        return [
            new("Aufbau", Enumerable.Range(0, cells/2).Select(i => Set(i, (uint)(1 + i/layer))).ToArray()),
            new("Tunnel", Enumerable.Range(0, edge).Select(x => Set(x + edge*mid + layer, 0)).ToArray()),
            new("Explosion", crater.ToArray()),
            new("Setzen", [Set(63, 1), Set(64, 1), Set(cells-1, 1)]),
            new("Ändern", [Set(63, 0), Set(64, uint.MaxValue), Set(cells-1, uint.MaxValue)]),
            new("Wiederherstellen", [Set(63, 1), Set(64, 1), Set(cells-1, 1)]),
            new("Löschen", [Set(63, 0), Set(64, 0), Set(cells-1, 0)])
        ];
    }

    internal interface IStore : IDisposable
    {
        string Format { get; }
        int Edge { get; }
        long Bytes { get; }
        uint this[int index] { get; set; }
    }

    internal record Result(string Reason, long PeakBytes, bool Changed = false);

    // One serial owner. Only Access lends the live store. A stale copy must
    // lose even if an intervening edit happens to restore identical cell values.
    internal sealed class Owner(IStore initial) : IDisposable
    {
        private IStore current = initial;
        private long version;
        private bool busy, copying, disposed;
        internal string Format => current.Format;
        internal long Bytes => current.Bytes;

        internal void Access(Action<IStore> action)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (busy) throw new InvalidOperationException("Verschachtelter Zugriff.");
            busy = true;
            version++;
            try { action(current); }
            finally { busy = false; }
        }

        internal A5.Features Analyze()
        {
            int n = current.Edge, occupied = 0, changes = 0;
            for (int i = 0; i < n*n*n; i++)
            {
                uint value = current[i];
                if (value != 0) occupied++;
                if (i % n > 0 && value != current[i-1]) changes++;
                if (i / n % n > 0 && value != current[i-n]) changes++;
                if (i >= n*n && value != current[i-n*n]) changes++;
            }
            return new(Format is "Binary" or "FullBool" ? "bool" : "uint32",
                n, occupied, changes, Format, "Read");
        }

        internal static void Verify(IStore store, uint[] expected)
        {
            int n = store.Edge;
            if (expected.Length != n*n*n) throw new InvalidDataException("Falsche Größe.");
            for (int i = 0; i < expected.Length; i++)
            {
                uint actual = store[i];
                if (actual != expected[i])
                    throw new InvalidDataException($"{store.Format} ({i%n},{i/n%n},{i/(n*n)}) Soll {expected[i]}, Ist {actual}");
            }
        }

        // reserve includes the planned target. Copy directly, without a staging buffer.
        internal Result TryChange(long expectedVersion, A5.Scenario budget, long reserve,
            Func<string, IStore> create, uint[] reference, CancellationToken token = default)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (busy || copying) return new("Belegt", 0);
            long source = Bytes;
            if (version != expectedVersion) return new("Veraltet", source);
            if (token.IsCancellationRequested) return new("Abbruch", source);
            if (reserve <= 0 || source > budget.PeakBytes - reserve)
                return new("Spitzenbudget", source);

            var from = current;
            string type = Format is "Binary" or "FullBool" ? "bool" : "uint32";
            string next = A5.Other(new(type, from.Edge, 0, 0, Format, "Read"));
            IStore? target = null;
            long peak = source;
            copying = true;
            try
            {
                target = create(next);
                if (ReferenceEquals(target, from))
                {
                    target = null;
                    return new("Gleiche Quelle", source);
                }
                if (target.Format != next || target.Edge != from.Edge)
                    return new("Falsches Ziel", source);
                int n = from.Edge;
                for (int i = 0; i < n*n*n; i++)
                {
                    token.ThrowIfCancellationRequested();
                    target[i] = from[i];
                }
                long held = target.Bytes;
                peak = checked(source + held);
                if (held > budget.HeldBytes || peak > budget.PeakBytes)
                    return new("Budget", peak);
                if (version != expectedVersion) return new("Veraltet", peak);
                Verify(target, reference);
                token.ThrowIfCancellationRequested();
                if (version != expectedVersion) return new("Veraltet", peak);
                current = target;
                target = null;
                version++;
            }
            catch (OperationCanceledException) { return new("Abbruch", peak); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return new($"Fehler: {ex.Message}", peak);
            }
            finally
            {
                copying = false;
                target?.Dispose();
            }
            from.Dispose();
            return new("Gewechselt", peak, true);
        }

        internal long Version => version;

        public void Dispose()
        {
            if (busy || copying) throw new InvalidOperationException("Aktiver Zugriff.");
            if (!disposed) current.Dispose();
            disposed = true;
        }
    }
}
