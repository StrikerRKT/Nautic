using Nautic.Core.Dol;
using Nautic.Core.Library;

namespace Nautic.Core.Firmware;

public enum BuildPurpose
{
    Production,
}

public sealed record PatchInputs(
    byte[] BaseDol,
    byte[]? ConfigIni,
    byte[] IplRom,
    IReadOnlyList<GameEntry> Games,
    byte[]? CubeLogo = null,
    int? InitialEntry = null);

public sealed record PatchedDol(byte[] Bytes, string ContractId, BuildPurpose Purpose, IReadOnlyList<SectionOverlap> Overlaps);

public static class PatchedDolBuilder
{
    public static PatchedDol Build(FirmwareContract contract, PatchInputs inputs, BuildPurpose purpose)
    {
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(inputs);

        if (purpose == BuildPurpose.Production && !contract.IsProductionEligible)
        {
            throw new FirmwareContractException(
                $"Contract '{contract.Id}' is not allowed to produce production artifacts (status '{contract.Status}').");
        }

        if (contract.SectionAlignment != DolFile.SectionAlignment)
        {
            throw new FirmwareContractException($"Unsupported section alignment {contract.SectionAlignment}.");
        }

        if (!contract.MatchesBaseDol(inputs.BaseDol))
        {
            throw new FirmwareContractException($"Base DOL does not match the SHA-256 recorded in contract '{contract.Id}'.");
        }

        byte[] dol = DolFile.NormalizeAlignment(inputs.BaseDol);
        if (inputs.ConfigIni is { Length: > 0 } config)
        {
            dol = DolFile.AppendDataSection(dol, contract.Config.Address, FirmwarePayloads.BuildConfig(contract.Config, config));
        }

        dol = DolFile.AppendDataSection(dol, contract.Ipl.Address, FirmwarePayloads.BuildIpl(contract.Ipl, inputs.IplRom));
        byte[] blob;
        if (contract.GameBlob.Format >= GameBlobV4.Version)
        {
            if (contract.Catalog is not { } catalog)
            {
                throw new FirmwareContractException($"Contract '{contract.Id}' has DLGL version {contract.GameBlob.Format} and no banner catalogue region.");
            }

            try
            {
                var payloads = GameBlobV4.Build(contract.GameBlob, catalog, inputs.Games, inputs.CubeLogo, inputs.InitialEntry);
                blob = payloads.Blob;
                dol = DolFile.AppendDataSection(dol, catalog.Address, payloads.Catalog);
            }
            catch (ArgumentException ex)
            {
                throw new FirmwareContractException($"The menu list does not fit contract '{contract.Id}': {ex.Message}", ex);
            }
        }

        else
        {
            throw new FirmwareContractException($"Contract '{contract.Id}' has DLGL version {contract.GameBlob.Format}; version {GameBlobV4.Version} is required.");
        }

        dol = DolFile.AppendDataSection(dol, contract.GameBlob.Address, blob);

        var overlaps = DolFile.FindOverlaps(DolHeader.Parse(dol));
        if (purpose == BuildPurpose.Production && overlaps.Count > 0)
        {
            throw new FirmwareContractException(
                "Patched DOL has overlapping sections: " + string.Join("; ", overlaps));
        }

        return new PatchedDol(dol, contract.Id, purpose, overlaps);
    }
}
