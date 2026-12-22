using System;
using FluentAssertions;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class FeedbackCaptureImageTests
{
    private const string FrameHeader = "FFC0000B080001000101011100";

    [Theory]
    [InlineData("FFD8" + FrameHeader + "FFD9")]
    [InlineData("FFD8" + "FFE000044A46" + FrameHeader + "FFD9")]
    public void Accepts_a_jpeg_with_a_frame_header(string hex)
    {
        var bytes = Convert.FromHexString(hex);

        FeedbackCaptureImage.Read("image/jpeg", Convert.ToBase64String(bytes)).Should().Equal(bytes);
    }

    [Theory]
    [InlineData("FFD8FF0011223344")]
    [InlineData("FFD8FFE000104A464946")]
    [InlineData("FFD8" + "FFDA0002" + FrameHeader)]
    [InlineData("FFD8" + "FFD9" + FrameHeader)]
    [InlineData("FFD8" + "FFE00002" + "0000" + FrameHeader)]
    [InlineData("FFD8" + "FFE00000" + FrameHeader)]
    [InlineData("FFD8FFE000044A46")]
    public void Rejects_a_jpeg_without_a_reachable_frame_header(string hex)
    {
        Rejects("image/jpeg", Convert.ToBase64String(Convert.FromHexString(hex)), "screenshot is not a valid image");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(12)]
    [InlineData(15)]
    public void Rejects_a_png_with_a_wrong_signature_or_header_byte(int index)
    {
        var bytes = Convert.FromBase64String(FeedbackCaptureFixture.Png);
        bytes[index] ^= 0x01;

        Rejects("image/png", Convert.ToBase64String(bytes), "screenshot is not a valid image");
    }

    [Theory]
    [InlineData("image/jpeg", FeedbackCaptureFixture.Png, "screenshot is not a valid image")]
    [InlineData("image/gif", FeedbackCaptureFixture.Png, "contentType must be image/png or image/jpeg")]
    [InlineData(null, FeedbackCaptureFixture.Png, "contentType must be image/png or image/jpeg")]
    [InlineData("image/png", "", "screenshot is required")]
    [InlineData("image/png", null, "screenshot is required")]
    [InlineData("image/png", "not base64!", "screenshot is not valid base64")]
    public void Rejects_a_missing_undecodable_or_mislabelled_screenshot(string contentType, string screenshot, string message)
    {
        Rejects(contentType, screenshot, message);
    }

    [Fact]
    public void Accepts_four_million_bytes_and_rejects_more()
    {
        FeedbackCaptureImage.Read("image/png", Convert.ToBase64String(PaddedPng(4_000_000))).Length.Should().Be(4_000_000);

        Rejects("image/png", Convert.ToBase64String(PaddedPng(4_000_001)), "screenshot exceeds 4000000 bytes");
        Rejects("image/png", Convert.ToBase64String(PaddedPng(4_000_003)), "screenshot exceeds 4000000 bytes");
    }

    private static byte[] PaddedPng(int length)
    {
        var bytes = Convert.FromBase64String(FeedbackCaptureFixture.Png);
        Array.Resize(ref bytes, length);
        return bytes;
    }

    private static void Rejects(string contentType, string screenshot, string message)
    {
        var act = () => FeedbackCaptureImage.Read(contentType, screenshot);
        act.Should().Throw<BadRequestException>().Which.Message.Should().Be(message);
    }
}
