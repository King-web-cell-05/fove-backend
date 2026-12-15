using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using fove_backend.Models;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using static fove_backend.Tests.ReportHelpers;

namespace fove_backend.Tests;

public sealed class PhotoTests : IDisposable
{
    private readonly FoveApiFactory _api = new();

    public void Dispose() => _api.Dispose();

    // Left half red, right half blue
    private static byte[] Image(
        int width = 400,
        int height = 200,
        SKEncodedImageFormat format = SKEncodedImageFormat.Jpeg)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Blue);
            using var red = new SKPaint { Color = SKColors.Red };
            canvas.DrawRect(0, 0, width / 2f, height, red);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 95);
        return data.ToArray();
    }

    // Adds an Exif block holding a "rotate me" note, followed by a hidden text
    private static byte[] WithExif(byte[] jpeg, byte orientation, string hidden)
    {
        byte[] tiff =
        [
            (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, // header
            0, 1,                                    // one entry
            0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, orientation, 0, 0,
            0, 0, 0, 0
        ];
        byte[] body = [.. "Exif\0\0"u8, .. tiff, .. Encoding.ASCII.GetBytes(hidden)];
        var length = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)(body.Length + 2));
        return [jpeg[0], jpeg[1], 0xFF, 0xE1, .. length, .. body, .. jpeg[2..]];
    }

    private static async Task<HttpResponseMessage> Upload(
        HttpClient client,
        string? reportId,
        byte[] file,
        string type = "image/jpeg")
    {
        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return await client.PostAsync($"/api/reports/{reportId}/photos", content);
    }

    private static async Task<string?> NewReport(HttpClient client) =>
        (await Submit(client)).GetProperty("id").GetString();

    private int StoredFiles() => Directory.Exists(_api.PhotoFolder)
        ? Directory.GetFiles(_api.PhotoFolder).Length
        : 0;

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg, "image/jpeg")]
    [InlineData(SKEncodedImageFormat.Png, "image/png")]
    [InlineData(SKEncodedImageFormat.Webp, "image/webp")]
    public async Task A_photo_is_stored_as_jpeg_and_listed_on_the_report(
        SKEncodedImageFormat format,
        string type)
    {
        var client = await _api.SignedIn();
        var id = await NewReport(client);

        var added = await Upload(client, id, Image(format: format), type);
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);

        var report = await client.GetFromJsonAsync<JsonElement>($"/api/reports/{id}");
        var photo = Assert.Single(report.GetProperty("photos").EnumerateArray());
        Assert.Equal(400, photo.GetProperty("width").GetInt32());

        var file = await client.GetAsync(added.Headers.Location);
        Assert.Equal("image/jpeg", file.Content.Headers.ContentType?.MediaType);
        Assert.True(file.Headers.CacheControl?.Private);
        Assert.Equal("nosniff", file.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal([0xFF, 0xD8], (await file.Content.ReadAsByteArrayAsync())[..2]);
    }

    [Fact]
    public async Task Hidden_details_are_removed_and_sideways_photos_are_turned_upright()
    {
        var client = await _api.SignedIn();
        var id = await NewReport(client);

        // 6 means "turn 90 degrees clockwise": the red left half belongs on top
        var upload = WithExif(Image(), orientation: 6, hidden: "HOME-GPS-POSITION");
        var added = await Upload(client, id, upload);
        var stored = await client.GetByteArrayAsync(added.Headers.Location);

        var text = Encoding.Latin1.GetString(stored);
        Assert.DoesNotContain("HOME-GPS-POSITION", text);
        Assert.DoesNotContain("Exif", text);

        using var photo = SKBitmap.Decode(stored);
        Assert.Equal((200, 400), (photo.Width, photo.Height));
        Assert.True(photo.GetPixel(100, 50).Red > 200);
        Assert.True(photo.GetPixel(100, 350).Blue > 200);
    }

    [Fact]
    public async Task Large_photos_are_scaled_down()
    {
        var client = await _api.SignedIn();

        var added = await Upload(client, await NewReport(client), Image(4000, 3000));
        var photo = await added.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(2048, photo.GetProperty("width").GetInt32());
        Assert.Equal(1536, photo.GetProperty("height").GetInt32());
    }

    [Fact]
    public async Task Files_that_are_not_complete_images_are_refused()
    {
        var client = await _api.SignedIn();
        var id = await NewReport(client);
        var whole = Image();

        byte[][] files =
        [
            [],
            "<script>alert(1)</script>"u8.ToArray(),
            "<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray(),
            whole[..(whole.Length / 2)]
        ];
        foreach (var file in files)
        {
            Assert.Equal(
                HttpStatusCode.BadRequest,
                (await Upload(client, id, file)).StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.UnsupportedMediaType,
            (await Upload(client, id, whole, "text/html")).StatusCode);
        Assert.Equal(0, StoredFiles());
    }

    [Fact]
    public async Task A_small_file_claiming_huge_dimensions_is_refused()
    {
        var client = await _api.SignedIn();

        // Rewrite the size in the PNG header to 30000 x 30000, with its checksum
        var png = Image(format: SKEncodedImageFormat.Png);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), 30000);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), 30000);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), Crc32(png.AsSpan(12, 17)));

        var response = await Upload(client, await NewReport(client), png, "image/png");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = uint.MaxValue;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) == 1 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }

        return ~crc;
    }

    [Fact]
    public async Task Photos_over_10_MB_are_refused()
    {
        var client = await _api.SignedIn();

        var response = await Upload(
            client,
            await NewReport(client),
            new byte[10 * 1024 * 1024 + 1]);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task A_report_can_have_four_photos()
    {
        var client = await _api.SignedIn();
        var id = await NewReport(client);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(HttpStatusCode.Created, (await Upload(client, id, Image())).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Conflict, (await Upload(client, id, Image())).StatusCode);
        Assert.Equal(4, StoredFiles());
    }

    [Fact]
    public async Task Closed_reports_take_no_more_photos()
    {
        var client = await _api.SignedIn();
        var id = await NewReport(client);
        await _api.QueryAsync(db => db.Hazards.ExecuteUpdateAsync(
            set => set.SetProperty(hazard => hazard.Status, HazardStatus.Resolved)));

        Assert.Equal(HttpStatusCode.Conflict, (await Upload(client, id, Image())).StatusCode);
    }

    [Fact]
    public async Task Other_people_cannot_see_or_add_photos()
    {
        var ada = await _api.SignedIn();
        var bola = await _api.SignedIn("bola@example.com");
        var id = await NewReport(ada);
        var photo = (await Upload(ada, id, Image())).Headers.Location;

        Assert.Equal(HttpStatusCode.NotFound, (await bola.GetAsync(photo)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Upload(bola, id, Image())).StatusCode);

        var visitor = _api.HttpsClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync(photo)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Upload(visitor, id, Image())).StatusCode);

        // A photo cannot be reached through one of Bola's own reports either
        var photoId = photo!.ToString().Split('/')[^1];
        var ownReport = await NewReport(bola);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await bola.GetAsync($"/api/reports/{ownReport}/photos/{photoId}")).StatusCode);
    }
}
