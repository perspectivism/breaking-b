using System.Globalization;

namespace BreakingB.Bulk.Reading;

/// <summary>
/// The envelope checks of EDI-07 level 1, for 837 and 835 files alike (docs/bulk-and-edi.md S1 sections 6 and 7.2; S3;
/// S18): functional groups of a supported implementation, one only where <paramref name="oneGroup"/> says so, and
/// transactions whose headers, trailers and counts agree.
/// </summary>
/// <param name="transaction">The transaction set identifier every ST01 must give.</param>
/// <param name="implementations">The GS08 values read.</param>
/// <param name="unsupported">The message refusing any other GS08 value.</param>
/// <param name="otherTransaction">The message refusing another ST01.</param>
/// <param name="oneGroup">
/// Whether an interchange holds one functional group: S1 says Medicare takes one in an 837 file; no CMS 835 source limits
/// a remittance file so.
/// </param>
internal sealed class X12Envelope(
    Segment header, string transaction, IReadOnlyCollection<string> implementations, Func<string, string> unsupported, string otherTransaction, bool oneGroup)
{
    private readonly HashSet<string> _transactionNumbers = [];
    private string? _group;
    private string? _version;
    private int _groups;
    private int _transactions;
    private string? _transaction;
    private long _segmentsInTransaction;

    public bool Ended { get; private set; }

    /// <summary>The functional group's implementation (GS08), once its header is read.</summary>
    public string? Implementation => _version;

    public void Count(Segment segment)
    {
        if (_transaction is not null)
        {
            _segmentsInTransaction++;
        }
    }

    public void RequireTransaction(Segment segment)
    {
        if (_transaction is null)
        {
            throw new UploadRejectedException($"Segment {segment.Number} is outside a transaction (ST to SE).");
        }
    }

    public void Check(Segment segment)
    {
        switch (segment.Id)
        {
            case "GS":
                if (_group is not null)
                {
                    throw new UploadRejectedException($"Segment {segment.Number} starts a functional group (GS) inside another.");
                }

                if (oneGroup && _groups > 0)
                {
                    throw new UploadRejectedException("The file has more than one functional group (GS); Medicare takes one per interchange.");
                }

                if (!implementations.Contains(segment[8]))
                {
                    throw new UploadRejectedException(unsupported(segment[8]));
                }

                _group = segment[6];
                _version = segment[8];
                _groups++;
                _transactions = 0;
                _transactionNumbers.Clear();
                break;
            case "ST":
                if (_group is null || _transaction is not null)
                {
                    throw new UploadRejectedException($"Segment {segment.Number} starts a transaction (ST) outside a functional group or inside another transaction.");
                }

                if (segment[1] != transaction)
                {
                    throw new UploadRejectedException(otherTransaction);
                }

                if (segment[3] != _version)
                {
                    throw new UploadRejectedException("The transaction header (ST) and its functional group header (GS) name different implementations.");
                }

                if (segment[2].Length is < 4 or > 9 || !_transactionNumbers.Add(segment[2]))
                {
                    throw new UploadRejectedException("A transaction control number (ST02) is missing, of the wrong length or used twice.");
                }

                _transaction = segment[2];
                _segmentsInTransaction = 1;
                _transactions++;
                break;
            case "SE":
                if (_transaction is null || segment[2] != _transaction)
                {
                    throw new UploadRejectedException("A transaction trailer (SE) does not match its header (ST). The file may be cut short or changed: export it again.");
                }

                if (!long.TryParse(segment[1], NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count != _segmentsInTransaction)
                {
                    throw new UploadRejectedException("A transaction trailer (SE) does not count the transaction's segments. The file may be cut short or changed: export it again.");
                }

                _transaction = null;
                break;
            case "GE":
                if (_group is null || _transaction is not null || segment[2] != _group || segment[1] != _transactions.ToString(CultureInfo.InvariantCulture))
                {
                    throw new UploadRejectedException("The functional group trailer (GE) does not match its header (GS) or its number of transactions. The file may be cut short or changed: export it again.");
                }

                _group = null;
                break;
            case "IEA":
                if (_group is not null || segment[2] != header[13] || segment[1] != _groups.ToString(CultureInfo.InvariantCulture))
                {
                    throw new UploadRejectedException("The interchange trailer (IEA) does not match its header (ISA) or its number of functional groups. The file may be cut short or changed: export it again.");
                }

                if (_groups == 0)
                {
                    throw new UploadRejectedException("The interchange holds no functional group.");
                }

                Ended = true;
                break;
        }
    }
}
