using System;
using System.Threading.Tasks;

namespace Eling.Core.Database;

/// <summary>One kept document count: the task that reads it, and when it stops being served.</summary>
internal sealed record CountEntry(
    Task<long?> Count,
    DateTimeOffset Expires);
