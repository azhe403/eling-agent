using System;
using System.Collections.Generic;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Services;

/// <summary>
/// Builds and owns one <see cref="InstanceContext"/> per instance. Each context
/// gets its own child provider, so one instance's API client and page view
/// models never leak into another's; the shared services are registered as
/// existing instances, so disposing a context never disposes them.
/// </summary>
public sealed class InstanceContextFactory(
    DesktopSettingsStore settings,
    BackendSupervisor supervisor,
    ILoggerFactory loggerFactory,
    InstanceHttpClientFactory httpClients)
{
    private readonly Dictionary<string, InstanceContext> _contexts = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public InstanceContext GetOrCreate(ElingInstance instance, InstanceConnection connection)
    {
        lock (_gate)
        {
            if (_contexts.TryGetValue(instance.Id, out var existing))
            {
                return existing;
            }

            var services = new ServiceCollection();
            services.AddSingleton(instance);
            services.AddSingleton(connection);
            services.AddSingleton<InstanceAddress>();
            services.AddSingleton(settings);
            services.AddSingleton(supervisor);
            services.AddSingleton(loggerFactory);
            services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
            services.AddSingleton(provider =>
            {
                var address = provider.GetRequiredService<InstanceAddress>();
                var client = new ElingApiClient(
                    () => address.Current,
                    provider.GetRequiredService<ILogger<ElingApiClient>>());
                client.HttpClientFactory = () => httpClients.Create(instance, address.Current);
                return client;
            });
            services.AddSingleton<ChatViewModel>();
            services.AddSingleton<FoldersViewModel>();
            services.AddSingleton<CodebaseFileViewModel>();
            services.AddSingleton<CodebaseViewModel>();
            services.AddSingleton<ApprovalsViewModel>();
            services.AddSingleton<ToolsViewModel>();
            services.AddSingleton<DatabasesViewModel>();
            services.AddSingleton<LogsViewModel>();
            services.AddSingleton<CommitLeaseViewModel>();
            services.AddSingleton<DocsViewModel>();
            services.AddSingleton<ShellSettingsViewModel>();
            services.AddSingleton<ShellJobsViewModel>();
            services.AddSingleton<ApikerViewModel>();
            services.AddSingleton<JudgeViewModel>();
            services.AddSingleton<HostBrowseViewModel>();
            services.AddSingleton<MemoryViewModel>();
            services.AddSingleton<AuditTrailViewModel>();
            services.AddSingleton<HomeViewModel>();

            var provider = services.BuildServiceProvider();
            var context = new InstanceContext(provider, loggerFactory.CreateLogger<InstanceContext>());
            _contexts.Add(instance.Id, context);
            return context;
        }
    }

    public InstanceContext? Get(string instanceId)
    {
        lock (_gate)
        {
            return _contexts.GetValueOrDefault(instanceId);
        }
    }

    public void Remove(string instanceId)
    {
        InstanceContext? context;
        lock (_gate)
        {
            if (!_contexts.Remove(instanceId, out context))
            {
                return;
            }
        }

        context.Dispose();
    }

    public void DisposeAll()
    {
        List<InstanceContext> contexts;
        lock (_gate)
        {
            contexts = new List<InstanceContext>(_contexts.Values);
            _contexts.Clear();
        }

        foreach (var context in contexts)
        {
            context.Dispose();
        }
    }
}
