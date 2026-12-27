namespace Eling.Core.Audit;

public static class AuditActorContext
{
    private static readonly AsyncLocal<AuditActor?> _asyncActor = new();

    public static AuditActor Current => _asyncActor.Value ?? AuditActor.Unknown;

    public static IDisposable Begin(AuditActor actor)
    {
        var previous = _asyncActor.Value;
        _asyncActor.Value = actor;
        return new Scope(previous);
    }

    private sealed class Scope(AuditActor? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _asyncActor.Value = previous;
        }
    }
}
