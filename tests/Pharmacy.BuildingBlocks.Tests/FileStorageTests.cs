using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using Pharmacy.BuildingBlocks.Infrastructure.Files;

namespace Pharmacy.BuildingBlocks.Tests;

public sealed class FileStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pms-files-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7 content");
    private static readonly byte[] Exe = [0x4D, 0x5A, 0x90, 0x00, 1, 2, 3];

    [Fact]
    public async Task Saved_file_can_be_read_back_unchanged()
    {
        var storage = new LocalFileStorage(_root);
        var id = await storage.SaveAsync(new MemoryStream(Png));

        await using var stream = await storage.OpenReadAsync(id);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);

        copy.ToArray().Should().Equal(Png);
    }

    [Fact]
    public async Task A_file_written_piece_by_piece_has_its_id_and_size_and_can_be_deleted_while_it_is_read()
    {
        var storage = new LocalFileStorage(_root);
        var id = Guid.CreateVersion7();
        var size = await storage.SaveAsync(id, async output =>
        {
            await output.WriteAsync(Png);
            await output.WriteAsync(Jpeg);
        });

        size.Should().Be(Png.Length + Jpeg.Length);
        await using var stream = await storage.OpenReadAsync(id);
        await storage.DeleteAsync(id);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        copy.ToArray().Should().Equal([.. Png, .. Jpeg]);
        await FluentActions.Awaiting(() => storage.OpenReadAsync(id)).Should().ThrowAsync<FileNotFoundException>();
    }

    [Fact]
    public async Task Opening_an_unknown_file_fails()
    {
        var storage = new LocalFileStorage(_root);

        var act = async () => await storage.OpenReadAsync(Guid.CreateVersion7());

        await act.Should().ThrowAsync<FileNotFoundException>();
    }

    [Fact] // the caller never controls the path: only generated GUID names reach the disk
    public async Task Stored_files_are_named_by_generated_id_only()
    {
        var storage = new LocalFileStorage(_root);
        await storage.SaveAsync(new MemoryStream(Png));
        await storage.SaveAsync(new MemoryStream(Jpeg));

        var names = Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).Select(Path.GetFileName).ToList();

        names.Should().HaveCount(2);
        names.Should().OnlyContain(n => Regex.IsMatch(n!, "^[0-9a-f]{32}$"));
    }

    [Fact]
    public async Task Deleted_file_is_gone()
    {
        var storage = new LocalFileStorage(_root);
        var id = await storage.SaveAsync(new MemoryStream(Png));

        await storage.DeleteAsync(id);

        var act = async () => await storage.OpenReadAsync(id);
        await act.Should().ThrowAsync<FileNotFoundException>();
    }

    [Theory]
    [InlineData("image/png", true)]
    [InlineData("image/jpeg", true)]
    [InlineData("application/pdf", true)]
    public void Prescription_files_accept_jpeg_png_and_pdf(string contentType, bool expected)
    {
        var bytes = contentType switch { "image/png" => Png, "image/jpeg" => Jpeg, _ => Pdf };

        FileValidator.Validate(FilePurpose.PrescriptionImage, contentType, bytes, bytes.Length).IsSuccess.Should().Be(expected);
    }

    [Fact] // SEC-I-06: wrong MIME vs real content
    public void Content_that_does_not_match_the_declared_type_is_rejected()
    {
        var result = FileValidator.Validate(FilePurpose.PrescriptionImage, "image/png", Exe, Exe.Length);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("FILES.CONTENT_MISMATCH");
    }

    [Fact]
    public void Types_outside_the_allow_list_are_rejected()
    {
        var result = FileValidator.Validate(FilePurpose.PrescriptionImage, "image/svg+xml", Encoding.UTF8.GetBytes("<svg onload=alert(1)>"), 20);

        result.Error!.Code.Should().Be("FILES.TYPE_NOT_ALLOWED");
    }

    [Fact]
    public void Files_over_the_limit_are_rejected()
    {
        var result = FileValidator.Validate(FilePurpose.PrescriptionImage, "image/png", Png, 10L * 1024 * 1024 + 1);

        result.Error!.Code.Should().Be("FILES.TOO_LARGE");
    }

    [Fact]
    public void Empty_files_are_rejected()
        => FileValidator.Validate(FilePurpose.PrescriptionImage, "application/pdf", [], 0).Error!.Code.Should().Be("FILES.EMPTY");

    [Theory] // US-08-05-AC4, TS-08-025, SEC-I-06: the content decides, whatever the browser says
    [InlineData("FFD8FFE000104A4649460001", "image/jpeg")]
    [InlineData("89504E470D0A1A0A0000000D", "image/png")]
    [InlineData("255044462D312E370A000000", "application/pdf")]
    [InlineData("000000186674797068656963", "image/heic")] // ....ftypheic
    [InlineData("000000186674797061766966", null)] // ....ftypavif
    [InlineData("4D5A90000300000004000000", null)] // a program
    [InlineData("3C73766720786D6C6E733D22", null)] // <svg
    [InlineData("FFD8", null)]
    public void The_type_of_a_prescription_file_is_found_from_its_content(string hex, string? expected)
        => FileValidator.Detect(FilePurpose.PrescriptionImage, Convert.FromHexString(hex), 100, 1000).Value.Should().Be(expected);

    [Theory]
    [InlineData(0, "FILES.EMPTY")]
    [InlineData(1000, null)]
    [InlineData(1001, "FILES.TOO_LARGE")]
    public void The_caller_sets_the_size_limit(long length, string? code)
        => FileValidator.Detect(FilePurpose.PrescriptionImage, Png, length, 1000).Error?.Code.Should().Be(code);

    [Fact]
    public void Import_files_allow_csv_and_xlsx_up_to_twenty_megabytes()
    {
        var csv = Encoding.UTF8.GetBytes("code,name\n1,Paracetol");
        var xlsx = new byte[] { 0x50, 0x4B, 0x03, 0x04, 1, 2 };

        FileValidator.Validate(FilePurpose.ImportFile, "text/csv", csv, 20L * 1024 * 1024).IsSuccess.Should().BeTrue();
        FileValidator.Validate(FilePurpose.ImportFile, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", xlsx, 100).IsSuccess.Should().BeTrue();
        FileValidator.Validate(FilePurpose.ImportFile, "text/csv", csv, 20L * 1024 * 1024 + 1).Error!.Code.Should().Be("FILES.TOO_LARGE");
    }
}
