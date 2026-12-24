#nullable enable

using System;
using System.IO;
using System.IO.Compression;
using UnityEngine;

namespace Mmd.UnityIntegration
{
    internal static class MmdPngDecoder
    {
        private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };

        private static readonly (int, int, int, int)[] Plain = { (0, 0, 1, 1) };
        private static readonly (int, int, int, int)[] Adam7 =
        {
            (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4),
            (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)
        };

        public static Texture2D Decode(byte[] bytes, string textureName)
        {
            return Decode(bytes, textureName, MmdTextureDecodeBudget.Default);
        }

        internal static Texture2D Decode(byte[] bytes, string textureName, MmdTextureDecodeBudget budget)
        {
            var decoded = DecodePixels(bytes, budget);
            return CreateTexture(decoded, textureName);
        }

        internal static (int width, int height, Color32[] pixels) DecodePixels(
            byte[] bytes, MmdTextureDecodeBudget budget, long pixelLimit = long.MaxValue,
            System.Threading.CancellationToken token = default)
        {
            if (bytes == null)
            {
                throw new ArgumentNullException(nameof(bytes));
            }

            budget.ValidateInputLength(bytes.LongLength);

            if (bytes.Length < Signature.Length || !HasSignature(bytes))
            {
                throw new ArgumentException("PNG signature is missing.", nameof(bytes));
            }

            int width = 0;
            int height = 0;
            byte bitDepth = 0;
            byte colorType = 0;
            bool interlaced = false;
            Color32[]? palette = null;
            bool hasAlphaTable = false;
            using var idat = new MemoryStream();
            int cursor = Signature.Length;
            int chunkCount = 0;
            bool sawHeader = false;
            bool sawImageData = false;
            bool sawEnd = false;
            while (cursor + 12 <= bytes.Length)
            {
                chunkCount++;
                if (chunkCount > budget.MaxPngChunkCount)
                {
                    throw new ArgumentException($"PNG chunk count exceeds the decode budget {budget.MaxPngChunkCount}.", nameof(bytes));
                }

                int length = ReadInt32BigEndian(bytes, cursor);
                cursor += 4;
                string chunkType = System.Text.Encoding.ASCII.GetString(bytes, cursor, 4);
                cursor += 4;
                if (length < 0 || length > bytes.Length - cursor - 4)
                {
                    throw new ArgumentException("PNG chunk length exceeds the file length.", nameof(bytes));
                }

                if (chunkType == "IHDR")
                {
                    if (sawHeader || sawImageData || chunkCount != 1 || length != 13)
                    {
                        throw new ArgumentException("PNG must contain one 13-byte IHDR as its first chunk.", nameof(bytes));
                    }

                    width = ReadInt32BigEndian(bytes, cursor);
                    height = ReadInt32BigEndian(bytes, cursor + 4);
                    bitDepth = bytes[cursor + 8];
                    colorType = bytes[cursor + 9];
                    if (bytes[cursor + 10] != 0 || bytes[cursor + 11] != 0 || bytes[cursor + 12] > 1)
                    {
                        throw new NotSupportedException("Unsupported PNG compression, filter, or interlace method.");
                    }

                    interlaced = bytes[cursor + 12] == 1;
                    sawHeader = true;
                }
                else if (colorType == 3 && chunkType == "PLTE")
                {
                    if (palette != null || sawImageData || length == 0 || length % 3 != 0 ||
                        bitDepth > 8 || length / 3 > (1 << bitDepth))
                        throw new ArgumentException("Invalid indexed PNG palette.");
                    palette = new Color32[length / 3];
                    for (int i = 0; i < palette.Length; i++)
                    {
                        int pos = cursor + i * 3;
                        palette[i] = new Color32(bytes[pos], bytes[pos+1], bytes[pos+2], 255);
                    }
                }
                else if (colorType == 3 && chunkType == "tRNS")
                {
                    if (palette == null || hasAlphaTable || sawImageData || length == 0 || length > palette.Length)
                        throw new ArgumentException("Invalid indexed PNG transparency.");
                    for (int i = 0; i < length; i++) palette[i].a = bytes[cursor+i];
                    hasAlphaTable = true;
                }
                else if (chunkType == "IDAT")
                {
                    if (!sawHeader || sawEnd)
                    {
                        throw new ArgumentException("PNG IDAT must follow IHDR and precede IEND.", nameof(bytes));
                    }

                    long combinedLength = checked(idat.Length + length);
                    budget.ValidateInputLength(combinedLength);
                    idat.Write(bytes, cursor, length);
                    sawImageData = true;
                }
                else if (chunkType == "IEND")
                {
                    if (!sawHeader || !sawImageData || length != 0)
                    {
                        throw new ArgumentException("PNG IEND must be empty and follow image data.", nameof(bytes));
                    }

                    sawEnd = true;
                    break;
                }

                cursor += length + 4;
            }

            if (!sawHeader || !sawImageData || !sawEnd)
            {
                throw new ArgumentException("PNG is missing required IHDR, IDAT, or IEND chunks.", nameof(bytes));
            }

            if (width <= 0 || height <= 0)
            {
                throw new ArgumentException("PNG width and height must be positive.", nameof(bytes));
            }

            if (colorType == 3)
            {
                if (palette == null || (bitDepth != 1 && bitDepth != 2 && bitDepth != 4 && bitDepth != 8))
                    throw new ArgumentException("Indexed PNG requires a palette and valid index depth.");
            }
            else if ((bitDepth != 8 && bitDepth != 16) || (colorType != 0 && colorType != 2 && colorType != 6))
            {
                throw new NotSupportedException($"PNG color type {colorType} with bit depth {bitDepth} is not supported.");
            }

            int sampleBytes = bitDepth / 8;
            int bytesPerPixel = palette != null ? 1 : GetChannelCount(colorType) * sampleBytes;
            budget.ValidateImageAndGetPngInflatedLength(width, height, bytesPerPixel);
            if ((long)width * height > pixelLimit) throw new ArgumentException("PNG exceeds the remaining staging space.");

            // Each Adam7 pass is independently filtered and byte-aligned, including packed palettes.
            var passes = interlaced ? Adam7 : Plain;
            int Count(int size, int start, int step) => size <= start ? 0 : 1 + (size - 1 - start) / step;
            int Stride(int count) => palette == null ? checked(count * bytesPerPixel) : checked((count * bitDepth + 7) / 8);
            long expected = 0;
            foreach (var (startX, startY, stepX, stepY) in passes)
            {
                int columns = Count(width, startX, stepX);
                if (columns > 0) expected += (Stride(columns) + 1L) * Count(height, startY, stepY);
            }
            if (expected > budget.MaxExpandedBytes || expected > int.MaxValue)
                throw new ArgumentException("PNG passes exceed the decode budget.");
            byte[] inflated = InflateZlib(idat.ToArray(), (int)expected);
            var pixels = new Color32[checked(width * height)];
            int offset = 0;
            foreach (var (startX, startY, stepX, stepY) in passes)
            {
                int columns = Count(width, startX, stepX);
                int rows = Count(height, startY, stepY);
                if (columns == 0 || rows == 0) continue;
                int stride = Stride(columns);
                var previous = new byte[stride];
                var current = new byte[stride];
                for (int y = 0; y < rows; y++)
                {
                    token.ThrowIfCancellationRequested();
                    byte filter = inflated[offset++];
                    Array.Copy(inflated, offset, current, 0, stride);
                    offset += stride;
                    Unfilter(current, previous, filter, bytesPerPixel);
                    int targetY = height - 1 - (startY + y * stepY);
                    for (int x = 0; x < columns; x++)
                    {
                        if (palette != null)
                        {
                            int bit = x * bitDepth;
                            int index = (current[bit / 8] >> (8 - bitDepth - bit % 8)) & ((1 << bitDepth) - 1);
                            if (index >= palette.Length) throw new ArgumentException("PNG index exceeds palette.");
                            pixels[targetY * width + startX + x * stepX] = palette[index];
                        }
                        else pixels[targetY * width + startX + x * stepX] = DecodePixel(current, x * bytesPerPixel, colorType, sampleBytes);
                    }

                    (previous, current) = (current, previous);
                }
            }

            return (width, height, pixels);
        }

        internal static Texture2D CreateTexture((int width, int height, Color32[] pixels) decoded, string textureName)
        {
            var (width, height, pixels) = decoded;
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false)
            {
                name = textureName
            };
            texture.SetPixels32(pixels);
            texture.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            return texture;
        }

        private static int GetChannelCount(byte colorType)
        {
            return colorType switch
            {
                0 => 1,
                2 => 3,
                6 => 4,
                _ => throw new NotSupportedException($"PNG color type {colorType} is not supported.")
            };
        }

        private static Color32 DecodePixel(byte[] row, int source, byte colorType, int sampleBytes)
        {
            // For 16-bit big-endian channels, the high byte gives the RGBA32 value.
            return colorType switch
            {
                0 => new Color32(row[source], row[source], row[source], 255),
                2 => new Color32(row[source], row[source + sampleBytes], row[source + 2 * sampleBytes], 255),
                6 => new Color32(row[source], row[source + sampleBytes], row[source + 2 * sampleBytes], row[source + 3 * sampleBytes]),
                _ => throw new NotSupportedException($"PNG color type {colorType} is not supported.")
            };
        }

        private static bool HasSignature(byte[] bytes)
        {
            for (int i = 0; i < Signature.Length; i++)
            {
                if (bytes[i] != Signature[i])
                {
                    return false;
                }
            }

            return true;
        }

        private static byte[] InflateZlib(byte[] bytes, int expectedLength)
        {
            if (bytes.Length < 6)
            {
                throw new ArgumentException("PNG zlib stream is too short.", nameof(bytes));
            }

            using var input = new MemoryStream(bytes, 2, bytes.Length - 6);
            using var deflate = new DeflateStream(input, CompressionMode.Decompress);
            var output = new byte[expectedLength];
            int offset = 0;
            while (offset < output.Length)
            {
                int read = deflate.Read(output, offset, output.Length - offset);
                if (read == 0)
                {
                    throw new ArgumentException("PNG image data ended before all rows were decoded.", nameof(bytes));
                }

                offset += read;
            }

            if (deflate.ReadByte() != -1)
            {
                throw new ArgumentException("PNG image data exceeds the expected row budget.", nameof(bytes));
            }

            return output;
        }

        private static void Unfilter(byte[] current, byte[] previous, byte filter, int bytesPerPixel)
        {
            for (int i = 0; i < current.Length; i++)
            {
                int left = i >= bytesPerPixel ? current[i - bytesPerPixel] : 0;
                int up = previous[i];
                int upLeft = i >= bytesPerPixel ? previous[i - bytesPerPixel] : 0;
                int predictor = filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => up,
                    3 => (left + up) >> 1,
                    4 => Paeth(left, up, upLeft),
                    _ => throw new NotSupportedException($"PNG filter {filter} is not supported.")
                };
                current[i] = unchecked((byte)(current[i] + predictor));
            }
        }

        private static int Paeth(int left, int up, int upLeft)
        {
            int p = left + up - upLeft;
            int pa = Math.Abs(p - left);
            int pb = Math.Abs(p - up);
            int pc = Math.Abs(p - upLeft);
            if (pa <= pb && pa <= pc)
            {
                return left;
            }

            return pb <= pc ? up : upLeft;
        }

        private static int ReadInt32BigEndian(byte[] bytes, int offset)
        {
            return (bytes[offset] << 24) |
                (bytes[offset + 1] << 16) |
                (bytes[offset + 2] << 8) |
                bytes[offset + 3];
        }
    }
}
