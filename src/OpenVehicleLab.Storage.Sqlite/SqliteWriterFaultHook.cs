using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Storage.Sqlite;

internal delegate void SqliteWriterFaultHook(WriterFaultPoint point, EvidenceBatch? batch);
