using Microsoft.Extensions.Options;

namespace Argos.Server.Tests;

/// <summary>Options fixes pour les tests.</summary>
internal static class TestOptions
{
    internal sealed class StaticMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
