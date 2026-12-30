using System.Security.Cryptography;
using System.Text;
[assembly:System.Runtime.CompilerServices.InternalsVisibleTo("Tests")]
namespace Samdive;

// Only a randomized in-memory verifier survives the explicit model check.
public sealed class CredentialProof {
    readonly byte[] salt=RandomNumberGenerator.GetBytes(32);
    readonly byte[] tag;
    public CredentialProof(string value) { tag=Compute(value); }
    byte[] Compute(string value) {
        byte[] bytes=Encoding.UTF8.GetBytes(value);
        try { return HMACSHA256.HashData(salt,bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    public bool Matches(string value) {
        var candidate=Compute(value);
        try {return CryptographicOperations.FixedTimeEquals(tag,candidate);}
        finally { CryptographicOperations.ZeroMemory(candidate); }
    }
}
