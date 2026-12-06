using System.Security.Cryptography;
using Pingra.Application.ApiKeys;

namespace Pingra.Infrastructure.Security;

internal sealed class RandomBytes : IRandomBytes
{
    public void Fill(byte[] buffer) => RandomNumberGenerator.Fill(buffer);
}
