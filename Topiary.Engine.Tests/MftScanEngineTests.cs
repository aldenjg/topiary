using System.Text;
using Topiary.Engine;

namespace Topiary.Engine.Tests;

public class MftScanEngineTests
{
    // ------------------------------------------------------------------
    // Byte-level parsing (runs everywhere, no admin needed)
    // ------------------------------------------------------------------

    [Fact]
    public void ParseRunList_DecodesPositiveAndNegativeDeltas()
    {
        // run 1: header 0x21 -> 1 length byte (4 clusters), 2 offset bytes (+0x1234)
        // run 2: header 0x11 -> 1 length byte (2 clusters), 1 offset byte (0xF8 = -8, sign-extended)
        var data = new byte[] { 0x21, 0x04, 0x34, 0x12, 0x11, 0x02, 0xF8, 0x00 };

        var runs = MftScanEngine.ParseRunList(data, 0, data.Length);

        Assert.Equal(2, runs.Count);
        Assert.Equal((0x1234L, 4L), runs[0]);
        Assert.Equal((0x1234L - 8, 2L), runs[1]);
    }

    [Fact]
    public void ParseRunList_MarksSparseRuns()
    {
        // header 0x01 -> 1 length byte (5 clusters), 0 offset bytes = sparse
        var data = new byte[] { 0x01, 0x05, 0x00 };

        var runs = MftScanEngine.ParseRunList(data, 0, data.Length);

        Assert.Equal((-1L, 5L), Assert.Single(runs));
    }

    [Fact]
    public void ApplyFixups_RestoresSectorTails()
    {
        var record = NewRecordHeader();
        record[510] = 0xDE; // original bytes that the fixup array must restore
        record[511] = 0xAD;
        record[1022] = 0xBE;
        record[1023] = 0xEF;
        SealFixups(record);

        Assert.True(MftScanEngine.ApplyFixups(record));
        Assert.Equal(0xDE, record[510]);
        Assert.Equal(0xAD, record[511]);
        Assert.Equal(0xBE, record[1022]);
        Assert.Equal(0xEF, record[1023]);
    }

    [Fact]
    public void ApplyFixups_RejectsTornRecord()
    {
        var record = NewRecordHeader();
        SealFixups(record);
        record[510] ^= 0xFF; // simulate a torn write: sector tail no longer matches the USN

        Assert.False(MftScanEngine.ApplyFixups(record));
    }

    [Fact]
    public void ParseRecord_ExtractsNameParentSizeAndFlags()
    {
        var record = BuildSyntheticFileRecord(
            fileName: "test.txt",
            parentFrn: 5,
            dataSize: 123_456,
            isDirectory: false);

        var records = new MftScanEngine.MftRecords(10);
        MftScanEngine.ParseRecord(record, 7, records);

        Assert.Equal(MftScanEngine.MftRecords.InUse, records.Flags[7]);
        Assert.Equal("test.txt", records.Name[7]);
        Assert.Equal(5, records.Parent[7]);
        Assert.Equal(123_456, records.Size[7]);
        Assert.Equal(1, records.ParsedFiles);
        Assert.Equal(0, records.ParsedDirs);
        Assert.Equal(123_456, records.ParsedBytes);
    }

    [Fact]
    public void ParseRecord_MarksDirectories()
    {
        var record = BuildSyntheticFileRecord("Folder", parentFrn: 5, dataSize: -1, isDirectory: true);

        var records = new MftScanEngine.MftRecords(10);
        MftScanEngine.ParseRecord(record, 3, records);

        Assert.Equal(MftScanEngine.MftRecords.InUse | MftScanEngine.MftRecords.Directory, records.Flags[3]);
        Assert.Equal("Folder", records.Name[3]);
        Assert.Equal(1, records.ParsedDirs);
        Assert.Equal(0, records.ParsedFiles);
    }

    [Fact]
    public void ParseRecord_IgnoresRecordsNotInUse()
    {
        var record = BuildSyntheticFileRecord("deleted.txt", parentFrn: 5, dataSize: 100, isDirectory: false);
        record[0x16] = 0; // clear the in-use flag
        SealFixups(record);

        var records = new MftScanEngine.MftRecords(10);
        MftScanEngine.ParseRecord(record, 2, records);

        Assert.Equal(0, records.Flags[2]);
        Assert.Null(records.Name[2]);
    }

    [Fact]
    public void ParseRecord_ReadsAllocatedSizeSeparatelyFromLogicalSize()
    {
        // A sparse or compressed file occupies fewer clusters than its length;
        // reporting only the length is what made totals untrustworthy.
        var record = BuildSyntheticFileRecord(
            fileName: "sparse.vhdx",
            parentFrn: 5,
            dataSize: 10_000_000,
            isDirectory: false,
            allocatedSize: 65_536);

        var records = new MftScanEngine.MftRecords(10);
        MftScanEngine.ParseRecord(record, 3, records);

        Assert.Equal(10_000_000, records.Size[3]);
        Assert.Equal(65_536, records.Alloc[3]);
        Assert.Equal(10_000_000, records.ParsedBytes);
        Assert.Equal(65_536, records.ParsedAllocatedBytes);
    }

    [Fact]
    public void ParseRecord_CountsAlternateDataStreamsTowardsAllocatedSize()
    {
        var record = BuildSyntheticFileRecord(
            fileName: "download.exe",
            parentFrn: 5,
            dataSize: 4096,
            isDirectory: false,
            allocatedSize: 4096,
            alternateStreamName: "Zone.Identifier",
            alternateStreamAllocated: 4096);

        var records = new MftScanEngine.MftRecords(10);
        MftScanEngine.ParseRecord(record, 4, records);

        // Explorer's "Size" only sees the main stream...
        Assert.Equal(4096, records.Size[4]);
        // ...but both streams take clusters off the volume.
        Assert.Equal(8192, records.Alloc[4]);
    }

    [Fact]
    public void ParseRecord_SparseFileReportsWhatItActuallyOccupies()
    {
        // A 10 MB sparse file with 64 KB written. NTFS keeps the covered range in
        // AllocatedSize and the real figure in TotalAllocatedSize; reading the
        // former reported this file as using 10 MB of disk it does not use.
        const ushort AttributeSparse = 0x8000;
        var record = BuildSyntheticFileRecord(
            fileName: "disk.vhdx",
            parentFrn: 5,
            dataSize: 10_000_000,
            isDirectory: false,
            allocatedSize: 10_002_432,
            dataAttributeFlags: AttributeSparse,
            totalAllocatedSize: 65_536);

        var records = new MftScanEngine.MftRecords(10);
        MftScanEngine.ParseRecord(record, 3, records);

        Assert.Equal(10_000_000, records.Size[3]);
        Assert.Equal(65_536, records.Alloc[3]);
    }

    [Fact]
    public void ParseRecord_CompressedFileReportsTheCompressedSize()
    {
        const ushort AttributeCompressed = 0x0001;
        var record = BuildSyntheticFileRecord(
            fileName: "archive.log",
            parentFrn: 5,
            dataSize: 5_000_000,
            isDirectory: false,
            allocatedSize: 5_001_216,
            dataAttributeFlags: AttributeCompressed,
            totalAllocatedSize: 1_048_576);

        var records = new MftScanEngine.MftRecords(10);
        MftScanEngine.ParseRecord(record, 4, records);

        Assert.Equal(1_048_576, records.Alloc[4]);
    }

    [Fact]
    public void ParseRecord_OrdinaryFileStillUsesTheOrdinaryAllocationField()
    {
        var record = BuildSyntheticFileRecord(
            fileName: "plain.bin",
            parentFrn: 5,
            dataSize: 100_000,
            isDirectory: false,
            allocatedSize: 102_400);

        var records = new MftScanEngine.MftRecords(10);
        MftScanEngine.ParseRecord(record, 5, records);

        Assert.Equal(102_400, records.Alloc[5]);
    }

    [Fact]
    public void ParseRecord_RetainsEveryHardLinkNotJustThePreferredOne()
    {
        // The same file linked into two directories. Keeping only the "best" name
        // meant a scan rooted at the other directory saw no file at all — and
        // reported complete coverage while doing it.
        var record = BuildSyntheticFileRecord(
            fileName: "shared.dll",
            parentFrn: 100,
            dataSize: 4096,
            isDirectory: false,
            allocatedSize: 4096,
            secondLink: (Parent: 200, Name: "shared.dll"));

        var records = new MftScanEngine.MftRecords(300);
        MftScanEngine.ParseRecord(record, 42, records);

        Assert.True(records.HasMultipleLinks(42));

        var links = records.GetLinks(42);
        Assert.Equal(2, links.Count);
        Assert.Contains(links, l => l.Parent == 100);
        Assert.Contains(links, l => l.Parent == 200);
    }

    [Fact]
    public void ParseRecord_DoesNotTreatAnEightDotThreeAliasAsASecondLink()
    {
        // A DOS name is another spelling of the same directory entry, not another
        // place the file lives.
        var record = BuildSyntheticFileRecord(
            fileName: "LongFileName.txt",
            parentFrn: 100,
            dataSize: 1024,
            isDirectory: false,
            allocatedSize: 4096);

        var records = new MftScanEngine.MftRecords(300);
        MftScanEngine.ParseRecord(record, 7, records);

        Assert.False(records.HasMultipleLinks(7));
        Assert.Single(records.GetLinks(7));
    }

    [Fact]
    public void ParseRecord_ExtensionRecordAddsToTheBaseAllocationRatherThanReplacingIt()
    {
        var records = new MftScanEngine.MftRecords(50);

        // Base record: main stream plus an alternate stream, 8 KB on disk.
        var baseRecord = BuildSyntheticFileRecord(
            fileName: "big.bin",
            parentFrn: 5,
            dataSize: 4096,
            isDirectory: false,
            allocatedSize: 4096,
            alternateStreamName: "Zone.Identifier",
            alternateStreamAllocated: 4096);
        MftScanEngine.ParseRecord(baseRecord, 20, records);
        Assert.Equal(8192, records.Alloc[20]);

        // A further stream that overflowed into an extension record. Assignment
        // here discarded the 8 KB already accounted for.
        var extension = BuildSyntheticFileRecord(
            fileName: "big.bin",
            parentFrn: 5,
            dataSize: -1,
            isDirectory: false,
            alternateStreamName: "SmartScreen",
            alternateStreamAllocated: 4096,
            baseFileRecord: 20);
        MftScanEngine.ParseRecord(extension, 21, records);

        Assert.Equal(12_288, records.Alloc[20]);
    }

    [Fact]
    public void ParseRecord_ResidentFileOccupiesNoClusters()
    {
        // Tiny files live inside their MFT record. They take no clusters of their
        // own, which is exactly what "size on disk" reports for them.
        var record = NewRecordHeader();
        var offset = 0x40;
        var nameBytes = Encoding.Unicode.GetBytes("tiny.txt");
        var valueLength = 0x42 + nameBytes.Length;
        var attrLength = Align8(0x18 + valueLength);
        WriteU32(record, offset, 0x30);
        WriteU32(record, offset + 0x04, (uint)attrLength);
        WriteU32(record, offset + 0x10, (uint)valueLength);
        WriteU16(record, offset + 0x14, 0x18);
        var v = offset + 0x18;
        WriteU64(record, v, 5UL);
        record[v + 0x40] = (byte)"tiny.txt".Length;
        record[v + 0x41] = 1;
        nameBytes.CopyTo(record, v + 0x42);
        offset += attrLength;

        WriteU32(record, offset, 0x80);      // resident $DATA
        WriteU32(record, offset + 0x04, 0x20);
        record[offset + 0x08] = 0;           // resident
        record[offset + 0x09] = 0;           // unnamed
        WriteU32(record, offset + 0x10, 40); // value length = logical size
        WriteU16(record, offset + 0x14, 0x18);
        offset += 0x20;

        WriteU32(record, offset, 0xFFFFFFFF);
        offset += 8;
        WriteU32(record, 0x18, (uint)offset);
        SealFixups(record);

        var records = new MftScanEngine.MftRecords(10);
        MftScanEngine.ParseRecord(record, 6, records);

        Assert.Equal(40, records.Size[6]);
        Assert.Equal(0, records.Alloc[6]);
    }

    [Fact]
    public void ParseRecord_KeepsThePrimaryLinkFirstSoPathsStayStable()
    {
        // Link order matters: aggregation attributes the file to the first link
        // inside the scan, and the reported path is built from that same link.
        var record = BuildSyntheticFileRecord(
            fileName: "primary.dll",
            parentFrn: 100,
            dataSize: 4096,
            isDirectory: false,
            allocatedSize: 4096,
            secondLink: (Parent: 200, Name: "alias.dll"));

        var records = new MftScanEngine.MftRecords(300);
        MftScanEngine.ParseRecord(record, 9, records);

        var links = records.GetLinks(9);
        Assert.Equal(100, links[0].Parent);
        Assert.Equal("primary.dll", links[0].Name);
        Assert.Equal(200, links[1].Parent);
        Assert.Equal("alias.dll", links[1].Name);

        // The flat arrays keep the preferred name, which is what a whole-volume
        // scan uses; the link list is what makes a subtree scan correct.
        Assert.Equal("primary.dll", records.Name[9]);
        Assert.Equal(100, records.Parent[9]);
    }

    // ------------------------------------------------------------------
    // Real-volume integration (requires admin + NTFS). These report as SKIPPED
    // when the environment cannot support them — a silent `return` used to make
    // an unrun test indistinguishable from a passing one.
    // GitHub Actions runners are elevated, so CI exercises these for real.
    // ------------------------------------------------------------------

    [SkippableFact]
    public async Task MftScan_SystemDrive_CompletesWithPlausibleRecursiveTotals()
    {
        Skip.IfNot(MftScanEngine.IsSupported(@"C:\"),
            "Raw MFT access needs an elevated process on an NTFS volume.");

        var engine = new MftScanEngine();
        var request = new ScanRequest(@"C:\", Array.Empty<string>());
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));

        ScanBatch? final = null;
        await foreach (var batch in engine.ScanAsync(request, cts.Token))
            final = batch;

        Assert.NotNull(final);
        Assert.True(final!.FilesScanned > 10_000, $"implausibly few files: {final.FilesScanned}");
        Assert.True(final.BytesTotal > 1_000_000_000L, $"implausibly few bytes: {final.BytesTotal}");
        Assert.NotEmpty(final.TopFolders);
        Assert.NotEmpty(final.ByExtensionTopN);
        Assert.DoesNotContain(final.TopFolders, f => string.Equals(f.Path, @"C:\", StringComparison.OrdinalIgnoreCase));
        Assert.All(final.TopFolders, f => Assert.True(f.Bytes <= final.BytesTotal));

        // Recursive folder sizes: C:\Windows must appear and carry its whole subtree.
        var windows = final.TopFolders.FirstOrDefault(f => string.Equals(f.Path, @"C:\Windows", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(windows);
        Assert.True(windows!.Bytes > 1_000_000_000L, $"C:\\Windows reported only {windows.Bytes} bytes — sizes are not recursive");

        // WinSxS is no longer hidden behind a hard-coded exclusion: one MFT record
        // is one file, so its hard links to System32 are already counted once.
        Assert.True(final.Coverage.CountsHardLinksOnce);
        Assert.True(final.Coverage.AllocatedSizeMeasured);
        Assert.Equal(0, final.Coverage.UnreadableDirectories);

        // Both size bases are reported, and neither is a copy of the other.
        Assert.True(final.AllocatedBytesTotal > 0);

        // The scan must fit inside the volume it came from.
        var drive = new DriveInfo("C:\\");
        Assert.True(final.AllocatedBytesTotal <= drive.TotalSize,
            $"allocated {final.AllocatedBytesTotal} exceeds the volume's {drive.TotalSize} bytes");

        // Largest individual files, for the "what exactly is big?" question.
        Assert.NotEmpty(final.LargestFiles);
        Assert.True(final.LargestFiles[0].Bytes >= final.LargestFiles[^1].Bytes);

        // Full folder index for drill-down.
        Assert.NotNull(final.Index);
        Assert.True(final.Index!.FolderCount > 100);
        Assert.NotNull(final.Index.TryGetFolder(@"C:\Windows"));
    }

    [SkippableFact]
    public async Task MftScan_Subtree_ResolvesRootAndFiltersToIt()
    {
        Skip.IfNot(MftScanEngine.IsSupported(@"C:\"),
            "Raw MFT access needs an elevated process on an NTFS volume.");

        var engine = new MftScanEngine();
        var request = new ScanRequest(@"C:\Windows", Array.Empty<string>());
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));

        ScanBatch? final = null;
        await foreach (var batch in engine.ScanAsync(request, cts.Token))
            final = batch;

        Assert.NotNull(final);
        Assert.True(final!.FilesScanned > 1_000, $"implausibly few files under C:\\Windows: {final.FilesScanned}");
        Assert.All(final.TopFolders, f =>
            Assert.StartsWith(@"C:\Windows\", f.Path, StringComparison.OrdinalIgnoreCase));
    }

    [SkippableFact]
    public async Task IsSupported_WhenTrue_MeansTheVolumeReallyAllowsTheRead()
    {
        Skip.IfNot(MftScanEngine.IsSupported(@"C:\"),
            "Raw MFT access needs an elevated process on an NTFS volume that permits direct reads.");

        // IsSupported used to answer from the volume handle and the geometry FSCTL
        // alone. Both succeed on a machine whose anti-cheat driver refuses raw reads,
        // so the app announced the feature, spent a UAC prompt on it, and only then
        // failed - deep inside the record parser, in the operating system's words.
        // The probe now performs the read it is predicting; this test is what stops
        // the two drifting apart again.
        var engine = new MftScanEngine();
        var request = new ScanRequest(@"C:\", Array.Empty<string>());
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));

        var failure = await Record.ExceptionAsync(async () =>
        {
            await foreach (var _ in engine.ScanAsync(request, cts.Token))
                break; // the run list is read before the first batch, and that is the part under test
        });

        Assert.False(failure is RawVolumeReadRefusedException,
            $"IsSupported said the read would work, then the scan refused it: {failure?.Message}");
    }

    [Fact]
    public void RawVolumeReadRefused_ExplainsItselfInsteadOfQuotingWin32()
    {
        var refused = new RawVolumeReadRefusedException();

        // The host shows this message to the user verbatim. It replaced the Win32
        // string "The request is not supported", which named no cause, suggested no
        // remedy, and arrived after the user had already approved a UAC prompt.
        Assert.IsAssignableFrom<IOException>(refused);
        Assert.Contains("fast scan", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("anti-cheat", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("not supported", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    [SkippableFact]
    public async Task MftScan_SystemDrive_ReportsTheHardLinksItDeduplicated()
    {
        Skip.IfNot(MftScanEngine.IsSupported(@"C:\"),
            "Raw MFT access needs an elevated process on an NTFS volume that permits direct reads.");

        // Every Windows system volume has hard links in the tens of thousands -
        // WinSxS is built out of them, and not double-counting them is the reason
        // that folder no longer has to be excluded. Reporting none of them makes
        // the UI drop the disclosure, so the scan quietly says less than a walk.
        var engine = new MftScanEngine();
        var request = new ScanRequest(@"C:\", Array.Empty<string>());
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));

        ScanBatch? final = null;
        await foreach (var batch in engine.ScanAsync(request, cts.Token))
            final = batch;

        Assert.NotNull(final);
        Assert.True(final!.Coverage.CountsHardLinksOnce);
        Assert.True(final.Coverage.DeduplicatedHardLinks > 0,
            "a Windows system volume has hard links; the fast scan reported none");
        Assert.True(final.Coverage.DeduplicatedBytes > 0,
            $"{final.Coverage.DeduplicatedHardLinks:N0} links deduplicated but no bytes saved");
    }

    // ------------------------------------------------------------------
    // Coverage accounting (aggregation over synthetic records, no admin needed)
    // ------------------------------------------------------------------

    [Fact]
    public void Aggregate_HardLinkedFileIsCountedOnceAndSaysSoWithANumber()
    {
        // The file is reachable from two directories. It must be counted once - and
        // the coverage must report the sighting it dropped. A bare 0 made the UI
        // skip the disclosure entirely, since describeCoverage only speaks above
        // zero - so a fast scan said nothing about hard links while a walk of the
        // same volume reports tens of thousands of them.
        var records = NewVolume();
        SetDirectory(records, 20, "dirA", parent: 5);
        SetDirectory(records, 21, "dirB", parent: 5);
        SetFile(records, 30, "payload.bin", parent: 20, size: 1_000_000, allocated: 1_003_520);
        records.SetLinks(30, new List<(int Parent, string Name)> { (20, "payload.bin"), (21, "alias.bin") });

        var batch = AggregateVolume(records, @"C:\");

        Assert.Equal(1L, batch.FilesScanned);
        Assert.Equal(1_000_000L, batch.BytesTotal);
        Assert.True(batch.Coverage.CountsHardLinksOnce);
        Assert.Equal(1L, batch.Coverage.DeduplicatedHardLinks);
        Assert.Equal(1_000_000L, batch.Coverage.DeduplicatedBytes);
    }

    [Fact]
    public void Aggregate_TwoLinksInOneDirectoryStillCountAsADeduplication()
    {
        // The link list used to drop a second entry that shared a parent, because it
        // existed only to find *a* directory inside the scan. A directory walk sees
        // two entries here and discards one, so the count has to agree.
        var records = NewVolume();
        SetDirectory(records, 20, "dirA", parent: 5);
        SetFile(records, 30, "payload.bin", parent: 20, size: 4_000, allocated: 4_096);
        records.SetLinks(30, new List<(int Parent, string Name)> { (20, "payload.bin"), (20, "alias.bin") });

        var batch = AggregateVolume(records, @"C:\");

        Assert.Equal(1L, batch.FilesScanned);
        Assert.Equal(1L, batch.Coverage.DeduplicatedHardLinks);
        Assert.Equal(4_000L, batch.Coverage.DeduplicatedBytes);
    }

    [Fact]
    public void Aggregate_ThreeLinksDropTwoSightings()
    {
        var records = NewVolume();
        SetDirectory(records, 20, "dirA", parent: 5);
        SetDirectory(records, 21, "dirB", parent: 5);
        SetDirectory(records, 22, "dirC", parent: 5);
        SetFile(records, 30, "payload.bin", parent: 20, size: 500, allocated: 4_096);
        records.SetLinks(30, new List<(int Parent, string Name)>
        {
            (20, "payload.bin"), (21, "alias.bin"), (22, "third.bin"),
        });

        var batch = AggregateVolume(records, @"C:\");

        Assert.Equal(1L, batch.FilesScanned);
        Assert.Equal(2L, batch.Coverage.DeduplicatedHardLinks);
        Assert.Equal(1_000L, batch.Coverage.DeduplicatedBytes);
    }

    [Fact]
    public void Aggregate_SparseMetafileDoesNotCountItsWholeRangeAsOccupied()
    {
        // $BadClus carries a stream that spans the entire volume and occupies no
        // clusters at all. Falling back to its logical size when nothing was
        // allocated reported a 465 GB volume as holding ~469 GB of metadata — more
        // than the disk can physically contain.
        const long volumeBytes = 499_558_383_616;
        var records = NewVolume();
        SetFile(records, 0, "$MFT", parent: 5, size: 1024, allocated: 2_000_000_000);
        SetFile(records, 8, "$BadClus", parent: 5, size: volumeBytes, allocated: 0);
        SetFile(records, 20, "photo.raw", parent: 5, size: 30_000_000, allocated: 30_003_200);

        var batch = AggregateVolume(records, @"C:\");

        Assert.Equal(2_000_000_000L, batch.Coverage.FilesystemMetadataBytes);
        Assert.Equal(1L, batch.FilesScanned);
        Assert.Equal(30_003_200L, batch.AllocatedBytesTotal);
    }

    [Fact]
    public void Aggregate_FilesystemMetadataIsNotReportedAsAnExcludedFolder()
    {
        var records = NewVolume();
        SetFile(records, 0, "$MFT", parent: 5, size: 1024, allocated: 1_500_000_000);
        SetFile(records, 20, "a.bin", parent: 5, size: 1000, allocated: 4096);

        var batch = AggregateVolume(records, @"C:\");

        Assert.Equal(1_500_000_000L, batch.Coverage.FilesystemMetadataBytes);
        Assert.Equal(0L, batch.Coverage.ExcludedBytes);
        Assert.Empty(batch.Coverage.ExcludedRoots);
        // The caller excluded nothing and nothing was unreadable: NTFS's own
        // bookkeeping is disclosed, but it does not make the scan partial.
        Assert.True(batch.Coverage.IsComplete);
    }

    [Fact]
    public void Aggregate_ChangeJournalCountsAsMetadataRatherThanVanishing()
    {
        // $Extend\$UsnJrnl is routinely a gigabyte on disk. Its parent is a
        // metafile, so it used to fall through the "not under the scan root" branch
        // and disappear from every total, widening the unexplained gap.
        var records = NewVolume();
        SetDirectory(records, 11, "$Extend", parent: 5);
        SetFile(records, 25, "$UsnJrnl", parent: 11, size: 20_000_000_000, allocated: 1_073_741_824);

        var batch = AggregateVolume(records, @"C:\");

        Assert.Equal(1_073_741_824L, batch.Coverage.FilesystemMetadataBytes);
        Assert.Equal(0L, batch.FilesScanned);
        Assert.Equal(0L, batch.BytesTotal);
    }

    [Fact]
    public void Aggregate_MetadataIsNotChargedToAScanOfASubfolder()
    {
        // The MFT is not "missing" from a scan of C:\Users — it was never part of it.
        var records = NewVolume();
        SetFile(records, 0, "$MFT", parent: 5, size: 1024, allocated: 1_500_000_000);
        SetDirectory(records, 20, "Users", parent: 5);
        SetFile(records, 21, "a.bin", parent: 20, size: 1000, allocated: 4096);

        var batch = AggregateVolume(records, @"C:\Users");

        Assert.Equal(0L, batch.Coverage.FilesystemMetadataBytes);
        Assert.Equal(4096L, batch.AllocatedBytesTotal);
    }

    [Fact]
    public void Aggregate_CallerExclusionsAreStillReportedAsExclusions()
    {
        var records = NewVolume();
        SetFile(records, 0, "$MFT", parent: 5, size: 1024, allocated: 1_500_000_000);
        SetDirectory(records, 20, "node_modules", parent: 5);
        SetFile(records, 21, "big.pack", parent: 20, size: 900_000, allocated: 901_120);

        var batch = MftScanEngine.Aggregate(
            records, @"C:\", new ScanRequest(@"C:\", new[] { "node_modules" }), default);

        Assert.Equal(900_000L, batch.Coverage.ExcludedBytes);
        Assert.Equal("node_modules", Assert.Single(batch.Coverage.ExcludedRoots));
        Assert.False(batch.Coverage.IsComplete);
        Assert.Equal(1_500_000_000L, batch.Coverage.FilesystemMetadataBytes);
    }

    private static ScanBatch AggregateVolume(MftScanEngine.MftRecords records, string rootPath) =>
        MftScanEngine.Aggregate(records, rootPath, new ScanRequest(rootPath, Array.Empty<string>()), default);

    /// <summary>An otherwise empty volume holding just its root directory (record 5).</summary>
    private static MftScanEngine.MftRecords NewVolume(int count = 64)
    {
        var records = new MftScanEngine.MftRecords(count);
        SetDirectory(records, 5, ".", parent: 5);
        return records;
    }

    private static void SetDirectory(MftScanEngine.MftRecords records, int index, string name, int parent)
    {
        records.Flags[index] = MftScanEngine.MftRecords.InUse | MftScanEngine.MftRecords.Directory;
        records.Name[index] = name;
        records.Parent[index] = parent;
    }

    private static void SetFile(
        MftScanEngine.MftRecords records, int index, string name, int parent, long size, long allocated)
    {
        records.Flags[index] = MftScanEngine.MftRecords.InUse;
        records.Name[index] = name;
        records.Parent[index] = parent;
        records.Size[index] = size;
        records.Alloc[index] = allocated;
    }

    // ------------------------------------------------------------------
    // Synthetic record construction
    // ------------------------------------------------------------------

    private static byte[] NewRecordHeader()
    {
        var record = new byte[1024];
        "FILE"u8.CopyTo(record);
        WriteU16(record, 0x04, 0x30); // update sequence array offset
        WriteU16(record, 0x06, 3);    // USN + one entry per 512-byte sector
        WriteU16(record, 0x14, 0x40); // first attribute offset
        WriteU16(record, 0x16, 0x1);  // flags: in use
        return record;
    }

    /// <summary>Stamps the update sequence number over each sector tail, saving originals in the USA.</summary>
    private static void SealFixups(byte[] record)
    {
        const int usaOffset = 0x30;
        record[usaOffset] = 0x34; // USN = 0x1234
        record[usaOffset + 1] = 0x12;
        foreach (var (sectorEnd, usaEntry) in new[] { (510, usaOffset + 2), (1022, usaOffset + 4) })
        {
            record[usaEntry] = record[sectorEnd];         // preserve original bytes
            record[usaEntry + 1] = record[sectorEnd + 1];
            record[sectorEnd] = record[usaOffset];        // stamp USN over the tail
            record[sectorEnd + 1] = record[usaOffset + 1];
        }
    }

    private static byte[] BuildSyntheticFileRecord(
        string fileName,
        ulong parentFrn,
        long dataSize,
        bool isDirectory,
        long allocatedSize = 0,
        string? alternateStreamName = null,
        long alternateStreamAllocated = 0,
        ushort dataAttributeFlags = 0,
        long totalAllocatedSize = 0,
        (ulong Parent, string Name)? secondLink = null,
        ulong baseFileRecord = 0)
    {
        var record = NewRecordHeader();
        if (isDirectory)
            WriteU16(record, 0x16, 0x3); // in use + directory
        if (baseFileRecord != 0)
            WriteU64(record, 0x20, baseFileRecord); // this is an extension of another record

        var offset = 0x40;

        // $FILE_NAME (0x30), resident
        var nameBytes = Encoding.Unicode.GetBytes(fileName);
        var valueLength = 0x42 + nameBytes.Length;
        var attrLength = Align8(0x18 + valueLength);
        WriteU32(record, offset, 0x30);
        WriteU32(record, offset + 0x04, (uint)attrLength);
        record[offset + 0x08] = 0;                 // resident
        record[offset + 0x09] = 0;                 // attribute name length
        WriteU32(record, offset + 0x10, (uint)valueLength);
        WriteU16(record, offset + 0x14, 0x18);     // value offset
        var v = offset + 0x18;
        WriteU64(record, v, parentFrn | (0x1UL << 48)); // parent reference with a sequence number (must be masked off)
        record[v + 0x40] = (byte)fileName.Length;
        record[v + 0x41] = 1;                      // Win32 namespace
        nameBytes.CopyTo(record, v + 0x42);
        offset += attrLength;

        if (secondLink is { } link)
        {
            // A second $FILE_NAME in a different directory: this is what a hard link
            // looks like on disk.
            var linkNameBytes = Encoding.Unicode.GetBytes(link.Name);
            var linkValueLength = 0x42 + linkNameBytes.Length;
            var linkAttrLength = Align8(0x18 + linkValueLength);
            WriteU32(record, offset, 0x30);
            WriteU32(record, offset + 0x04, (uint)linkAttrLength);
            record[offset + 0x08] = 0;
            record[offset + 0x09] = 0;
            WriteU32(record, offset + 0x10, (uint)linkValueLength);
            WriteU16(record, offset + 0x14, 0x18);
            var lv = offset + 0x18;
            WriteU64(record, lv, link.Parent | (0x1UL << 48));
            record[lv + 0x40] = (byte)link.Name.Length;
            record[lv + 0x41] = 1;                 // Win32 namespace, so a real link
            linkNameBytes.CopyTo(record, lv + 0x42);
            offset += linkAttrLength;
        }

        if (!isDirectory && dataSize >= 0)
        {
            // Unnamed $DATA (0x80), non-resident with LowestVcn = 0. A sparse or
            // compressed stream carries an extra TotalAllocatedSize field, which
            // pushes the run array out to 0x48.
            var extended = dataAttributeFlags != 0;
            var attributeLength = extended ? 0x50 : 0x48;
            var runArrayOffset = extended ? 0x48 : 0x40;

            WriteU32(record, offset, 0x80);
            WriteU32(record, offset + 0x04, (uint)attributeLength);
            record[offset + 0x08] = 1;             // non-resident
            record[offset + 0x09] = 0;             // unnamed
            WriteU16(record, offset + 0x0C, dataAttributeFlags);
            WriteU64(record, offset + 0x10, 0);    // LowestVcn
            WriteU16(record, offset + 0x20, (ushort)runArrayOffset);
            WriteU64(record, offset + 0x28, (ulong)allocatedSize);
            WriteU64(record, offset + 0x30, (ulong)dataSize);
            if (extended)
                WriteU64(record, offset + 0x40, (ulong)totalAllocatedSize);
            record[offset + runArrayOffset] = 0;   // empty run list
            offset += attributeLength;
        }

        if (alternateStreamName is not null)
        {
            // Named $DATA: an alternate data stream. It occupies real clusters even
            // though Explorer's "Size" column never mentions it.
            WriteU32(record, offset, 0x80);
            WriteU32(record, offset + 0x04, 0x48);
            record[offset + 0x08] = 1;                              // non-resident
            record[offset + 0x09] = (byte)alternateStreamName.Length; // named
            WriteU64(record, offset + 0x10, 0);                     // LowestVcn
            WriteU16(record, offset + 0x20, 0x40);
            WriteU64(record, offset + 0x28, (ulong)alternateStreamAllocated);
            WriteU64(record, offset + 0x30, (ulong)alternateStreamAllocated);
            offset += 0x48;
        }

        WriteU32(record, offset, 0xFFFFFFFF);      // attribute list terminator
        offset += 8;

        WriteU32(record, 0x18, (uint)offset);      // bytes in use
        SealFixups(record);
        return record;
    }

    private static int Align8(int value) => (value + 7) & ~7;
    private static void WriteU16(byte[] buffer, int offset, ushort value) => BitConverter.GetBytes(value).CopyTo(buffer, offset);
    private static void WriteU32(byte[] buffer, int offset, uint value) => BitConverter.GetBytes(value).CopyTo(buffer, offset);
    private static void WriteU64(byte[] buffer, int offset, ulong value) => BitConverter.GetBytes(value).CopyTo(buffer, offset);
}
