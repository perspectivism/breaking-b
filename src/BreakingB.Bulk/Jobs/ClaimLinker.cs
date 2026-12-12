using BreakingB.Bulk.Reading;

namespace BreakingB.Bulk.Jobs;

/// <summary>
/// Matches the claims of one file by patient and billing provider while it is read (EDI-14, ADR 0009). The identifiers
/// stay in this object, in memory, for the read only; each distinct one gets a number counting from 1 within the job,
/// and only the numbers are stored. A patient identifier seen with different birth dates is uncertain: none of its
/// claims is linked, and each is reported.
/// </summary>
public sealed class ClaimLinker
{
    private readonly Dictionary<string, (int Number, string? BirthDate)> _patients = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _providers = new(StringComparer.Ordinal);
    private readonly HashSet<int> _uncertain = [];

    /// <summary>Patient numbers whose claims must not be linked.</summary>
    public IReadOnlyCollection<int> Uncertain => _uncertain;

    /// <summary>The claim's patient and provider numbers; null where the file does not identify one.</summary>
    public (int? Patient, int? Provider) Number(ClaimParties? parties)
    {
        if (parties is null)
        {
            return (null, null);
        }

        int? patient = null;
        if (parties.Patient is { } id)
        {
            if (_patients.TryGetValue(id, out var seen))
            {
                if (seen.BirthDate != parties.BirthDate)
                {
                    _uncertain.Add(seen.Number);
                }

                patient = seen.Number;
            }
            else
            {
                patient = _patients.Count + 1;
                _patients[id] = (patient.Value, parties.BirthDate);
            }
        }

        int? provider = null;
        if (parties.Provider is { } npi)
        {
            if (!_providers.TryGetValue(npi, out var number))
            {
                number = _providers.Count + 1;
                _providers[npi] = number;
            }

            provider = number;
        }

        return (patient, provider);
    }
}
