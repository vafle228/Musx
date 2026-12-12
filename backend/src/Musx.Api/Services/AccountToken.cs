using System.Security.Cryptography;
using System.Text;
using Musx.Api.Exceptions;
using Musx.Api.Models.Responses;

namespace Musx.Api.Services;

internal static class AccountToken
{
    private const int TokenBytes = 32;

    public static string Create() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(TokenBytes));

    public static string Hash(string token, ApiError invalid)
    {
        if (token.Length != TokenBytes * 2 || !token.All(char.IsAsciiHexDigit))
            throw new ApiException(invalid);

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(token)));
    }
}
