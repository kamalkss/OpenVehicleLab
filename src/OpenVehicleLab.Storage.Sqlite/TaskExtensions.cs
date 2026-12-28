using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Storage.Sqlite;

internal static class TaskExtensions
{
    public static async ValueTask AsValueTask<T>(this Task<T> task) =>
        await task.ConfigureAwait(false);
}
