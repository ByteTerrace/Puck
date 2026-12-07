namespace Puck.Input.Hid;

/// <summary>
/// The report ids a collection declares for one report type, as a 256-bit set (a report id is one byte).
/// </summary>
/// <param name="Low">Ids 0 to 127.</param>
/// <param name="High">Ids 128 to 255.</param>
public readonly record struct HidReportIdSet(UInt128 Low, UInt128 High) {
    /// <summary>Whether <paramref name="reportId"/> is in the set.</summary>
    /// <param name="reportId">The report id.</param>
    /// <returns><see langword="true"/> if the set holds the id.</returns>
    public bool Contains(byte reportId) => (reportId < 128)
        ? (((Low >> reportId) & UInt128.One) != UInt128.Zero)
        : (((High >> (reportId - 128)) & UInt128.One) != UInt128.Zero);
    /// <summary>The set with <paramref name="reportId"/> added.</summary>
    /// <param name="reportId">The report id.</param>
    /// <returns>The widened set.</returns>
    public HidReportIdSet With(byte reportId) => (reportId < 128)
        ? (this with { Low = (Low | (UInt128.One << reportId)) })
        : (this with { High = (High | (UInt128.One << (reportId - 128))) });
}

/// <summary>
/// One top-level collection of a HID report descriptor, measured the way the Windows HID parser's
/// <c>HidP_GetCaps</c> measures it, so a transport that reads a raw descriptor (Linux <c>hidraw</c>) describes a
/// device exactly as the Windows transport does: each report length is the collection's longest report of that
/// type in whole bytes plus the leading report id byte, or zero when it declares none.
/// </summary>
/// <param name="UsagePage">The collection's usage page.</param>
/// <param name="Usage">The collection's usage.</param>
/// <param name="InputReportByteLength">The longest input report, report id byte included.</param>
/// <param name="OutputReportByteLength">The longest output report, report id byte included.</param>
/// <param name="FeatureReportByteLength">The longest feature report, report id byte included.</param>
/// <param name="InputReportIds">The ids of the collection's input reports (id 0 when the device numbers none).</param>
public readonly record struct HidCollectionCaps(
    ushort UsagePage,
    ushort Usage,
    int InputReportByteLength,
    int OutputReportByteLength,
    int FeatureReportByteLength,
    HidReportIdSet InputReportIds
);

/// <summary>
/// Parses a HID report descriptor (Device Class Definition for HID 1.11, section 6.2.2) into its top-level
/// collections. Only what the transports need is read: each top-level collection's usage, the bit length of every
/// report it declares, and whether the device numbers its reports.
/// </summary>
public static class HidReportDescriptor {
    private const int MainType = 0;
    private const int GlobalType = 1;
    private const int LocalType = 2;
    private const int TagInput = 0x8;
    private const int TagOutput = 0x9;
    private const int TagCollection = 0xA;
    private const int TagFeature = 0xB;
    private const int TagEndCollection = 0xC;
    private const int TagUsagePage = 0x0;
    private const int TagReportSize = 0x7;
    private const int TagReportId = 0x8;
    private const int TagReportCount = 0x9;
    private const int TagPush = 0xA;
    private const int TagPop = 0xB;
    private const int TagUsage = 0x0;
    private const int TagUsageMinimum = 0x1;

    /// <summary>Parses <paramref name="descriptor"/> into its top-level collections, in declaration order.</summary>
    /// <param name="descriptor">The raw report descriptor.</param>
    /// <param name="numberedReports">Whether any report carries a report id; when none does, the device's
    /// reports travel without a leading id byte and the transport supplies id 0.</param>
    /// <returns>The top-level collections; empty for a descriptor that declares none.</returns>
    public static HidCollectionCaps[] ParseTopLevelCollections(ReadOnlySpan<byte> descriptor, out bool numberedReports) {
        var collections = new List<HidCollectionCaps>();
        // Bits per (report type, report id) within the current top-level collection; index = type * 256 + id.
        var bits = new int[3 * 256];
        var globals = new Stack<(uint UsagePage, uint ReportSize, uint ReportCount, byte ReportId)>();
        var usagePage = 0U;
        var reportSize = 0U;
        var reportCount = 0U;
        var reportId = (byte)0;
        var firstUsage = default(uint?);
        var depth = 0;
        var collectionUsagePage = (ushort)0;
        var collectionUsage = (ushort)0;
        var inputIds = default(HidReportIdSet);

        numberedReports = false;

        for (var index = 0; index < descriptor.Length;) {
            var prefix = descriptor[index];

            if (prefix == 0xFE) { // long item: [0xFE][size][tag][data...]; none is defined, so skip it
                index += ((index + 1) < descriptor.Length) ? (3 + descriptor[index + 1]) : descriptor.Length;
                continue;
            }

            var size = ((prefix & 0x3) == 0x3) ? 4 : (prefix & 0x3);
            var type = ((prefix >> 2) & 0x3);
            var tag = (prefix >> 4);

            if ((index + 1 + size) > descriptor.Length) {
                break;
            }

            var data = 0U;

            for (var byteIndex = 0; byteIndex < size; ++byteIndex) {
                data |= ((uint)descriptor[index + 1 + byteIndex] << (8 * byteIndex));
            }

            index += (1 + size);

            switch (type) {
                case MainType:
                    switch (tag) {
                        case TagInput:
                        case TagOutput:
                        case TagFeature:
                            if (depth > 0) {
                                var reportType = (tag == TagInput) ? 0 : ((tag == TagOutput) ? 1 : 2);

                                bits[(reportType * 256) + reportId] += (int)(reportSize * reportCount);

                                if (reportType == 0) {
                                    inputIds = inputIds.With(reportId: reportId);
                                }
                            }

                            break;
                        case TagCollection:
                            if (depth == 0) {
                                var usage = firstUsage ?? 0U;

                                // A four-byte usage is extended: its high word is the usage page.
                                collectionUsagePage = (ushort)((usage > 0xFFFF) ? (usage >> 16) : usagePage);
                                collectionUsage = (ushort)usage;
                                inputIds = default;
                                Array.Clear(array: bits);
                            }

                            ++depth;
                            break;
                        case TagEndCollection:
                            if ((depth > 0) && (--depth == 0)) {
                                collections.Add(item: new HidCollectionCaps(
                                    FeatureReportByteLength: LongestReport(bits: bits, reportType: 2),
                                    InputReportByteLength: LongestReport(bits: bits, reportType: 0),
                                    InputReportIds: inputIds,
                                    OutputReportByteLength: LongestReport(bits: bits, reportType: 1),
                                    Usage: collectionUsage,
                                    UsagePage: collectionUsagePage
                                ));
                            }

                            break;
                    }

                    firstUsage = null; // local items apply to the next main item only
                    break;
                case GlobalType:
                    switch (tag) {
                        case TagUsagePage: usagePage = data; break;
                        case TagReportSize: reportSize = data; break;
                        case TagReportCount: reportCount = data; break;
                        case TagReportId:
                            reportId = (byte)data;
                            numberedReports = true;
                            break;
                        case TagPush: globals.Push(item: (usagePage, reportSize, reportCount, reportId)); break;
                        case TagPop when (globals.Count > 0):
                            (usagePage, reportSize, reportCount, reportId) = globals.Pop();
                            break;
                    }

                    break;
                case LocalType when ((tag is TagUsage or TagUsageMinimum) && (firstUsage is null)):
                    firstUsage = data;
                    break;
            }
        }

        return [.. collections];
    }

    private static int LongestReport(int[] bits, int reportType) {
        var longest = -1;

        foreach (var reportBits in bits.AsSpan(start: reportType * 256, length: 256)) {
            longest = Math.Max(val1: longest, val2: (reportBits > 0) ? reportBits : -1);
        }

        return (longest < 0) ? 0 : (((longest + 7) / 8) + 1);
    }
}
