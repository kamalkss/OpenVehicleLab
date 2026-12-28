using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

internal sealed class FailingAfterFirstBatchStore : ISessionStore
{
    public ValueTask<ISessionWriter> CreateSessionAsync(
        SessionInitRequest request,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult<ISessionWriter>(new FailingWriter(request.SessionId));
}
