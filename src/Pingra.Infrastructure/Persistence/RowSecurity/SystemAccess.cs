namespace Pingra.Infrastructure.Persistence.RowSecurity;

/// <summary>
/// The narrow way past row level security, for the reads that must span all tenants (ADR 0020). While it is open, the
/// connection of this scope sees every tenant. Only classes that an architecture test names may use it.
/// </summary>
public sealed class SystemAccess
{
    private int _depth;

    public bool IsOpen => _depth > 0;

    public IDisposable Open()
    {
        _depth++;
        return new Closer(this);
    }

    private sealed class Closer(SystemAccess access) : IDisposable
    {
        private bool _closed;

        public void Dispose()
        {
            if (!_closed)
            {
                _closed = true;
                access._depth--;
            }
        }
    }
}
