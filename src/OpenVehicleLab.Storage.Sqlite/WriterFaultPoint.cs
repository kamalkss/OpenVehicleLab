using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Storage.Sqlite;

internal enum WriterFaultPoint
{
    None = 0,
    BeforeCursorUpdate = 1,
    AfterCursorUpdateBeforeCommit = 2,
    AfterCommitBeforeAck = 3,
    OnFinalization = 4,
}
