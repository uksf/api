using UKSF.Api.Core.Exceptions;

namespace UKSF.Api.Services;

public static class FeedbackCaptureImage
{
    public static byte[] Read(string contentType, string screenshotBase64)
    {
        if (contentType is not ("image/png" or "image/jpeg"))
        {
            throw new BadRequestException("contentType must be image/png or image/jpeg");
        }

        if (string.IsNullOrEmpty(screenshotBase64))
        {
            throw new BadRequestException("screenshot is required");
        }

        var maxChars = ((FeedbackCaptureLimits.ScreenshotMaxBytes + 2) / 3) * 4;
        if (screenshotBase64.Length > maxChars)
        {
            throw new BadRequestException($"screenshot exceeds {FeedbackCaptureLimits.ScreenshotMaxBytes} bytes");
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(screenshotBase64);
        }
        catch (FormatException)
        {
            throw new BadRequestException("screenshot is not valid base64");
        }

        if (bytes.Length > FeedbackCaptureLimits.ScreenshotMaxBytes)
        {
            throw new BadRequestException($"screenshot exceeds {FeedbackCaptureLimits.ScreenshotMaxBytes} bytes");
        }

        if (bytes.Length < 8 || !Matches(bytes, contentType))
        {
            throw new BadRequestException("screenshot is not a valid image");
        }

        return bytes;
    }

    public static bool Matches(byte[] bytes, string contentType)
    {
        return contentType == "image/png" ? Png(bytes) : Jpeg(bytes);
    }

    private static bool Png(byte[] bytes)
    {
        return bytes.Length >= 24 &&
               bytes[0] == 0x89 &&
               bytes[1] == 0x50 &&
               bytes[2] == 0x4E &&
               bytes[3] == 0x47 &&
               bytes[12] == (byte)'I' &&
               bytes[13] == (byte)'H' &&
               bytes[14] == (byte)'D' &&
               bytes[15] == (byte)'R';
    }

    private static bool Jpeg(byte[] bytes)
    {
        if (bytes.Length < 4 || bytes[0] != 0xFF || bytes[1] != 0xD8 || bytes[2] != 0xFF)
        {
            return false;
        }

        var index = 2;
        while (index + 1 < bytes.Length)
        {
            if (bytes[index] != 0xFF)
            {
                return false;
            }

            while (index < bytes.Length && bytes[index] == 0xFF)
            {
                index++;
            }

            if (index >= bytes.Length)
            {
                return false;
            }

            var marker = bytes[index++];
            if (marker is 0xD8 or 0xD9 or 0xDA or 0x01 || marker is >= 0xD0 and <= 0xD7)
            {
                if (marker is 0xD9 or 0xDA)
                {
                    return false;
                }

                continue;
            }

            if (marker is >= 0xC0 and <= 0xCF && marker is not 0xC4 and not 0xC8 and not 0xCC)
            {
                return true;
            }

            if (index + 1 >= bytes.Length)
            {
                return false;
            }

            var length = (bytes[index] << 8) + bytes[index + 1];
            if (length < 2 || index + length > bytes.Length)
            {
                return false;
            }

            index += length;
        }

        return false;
    }
}
