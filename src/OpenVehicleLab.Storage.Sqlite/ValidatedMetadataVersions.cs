namespace OpenVehicleLab.Storage.Sqlite;

internal sealed record ValidatedMetadataVersions(
    string SchemaVersion,
    string CanonicalVersion
);
