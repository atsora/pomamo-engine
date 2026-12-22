// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using NUnit.Framework;

namespace Lemoine.Conversion.UnitTests
{
  /// <summary>
  /// Unit tests of <see cref="EncryptString"/>
  /// </summary>
  public class EncryptString_UnitTest
  {
    // Encrypted by the former implementation (RijndaelManaged on .NET Framework)
    const string SHORT_PLAIN = "secret";
    const string SHORT_PASSPHRASE = "passphrase";
    const string SHORT_CIPHER = "51bKs/zfZWfcjURcJfh+Bw==";
    const string LONG_PLAIN = "A rather long value of an ini file, longer than one block or two: 0123456789 éàü";
    const string LONG_PASSPHRASE = "Atsora test passphrase";
    const string LONG_CIPHER = "QmCm3u2lcsv6DsGbpaIYPC/pRtuoQsMTuRunJ2YErWEm39FnkZEn1l2NotkTeJ59VhqYHtYmCpiUiKdkji2QWCwluAL2MZYfzVp4XEi7EcY/TxOytPzJKM9dsp2jxCdB";

    /// <summary>
    /// The encrypted strings are the same as the ones of the former RijndaelManaged implementation
    /// </summary>
    [Test]
    public void TestEncryptCompatibility ()
    {
      Assert.Multiple (() => {
        Assert.That (EncryptString.Encrypt (SHORT_PLAIN, SHORT_PASSPHRASE), Is.EqualTo (SHORT_CIPHER));
        Assert.That (EncryptString.Encrypt (LONG_PLAIN, LONG_PASSPHRASE), Is.EqualTo (LONG_CIPHER));
      });
    }

    /// <summary>
    /// The strings encrypted by the former implementation are decrypted completely, even the long ones
    /// </summary>
    [Test]
    public void TestDecryptCompatibility ()
    {
      Assert.Multiple (() => {
        Assert.That (EncryptString.Decrypt (SHORT_CIPHER, SHORT_PASSPHRASE), Is.EqualTo (SHORT_PLAIN));
        Assert.That (EncryptString.Decrypt (LONG_CIPHER, LONG_PASSPHRASE), Is.EqualTo (LONG_PLAIN));
      });
    }

    /// <summary>
    /// Round trip of a long string
    /// </summary>
    [Test]
    public void TestRoundTrip ()
    {
      var plain = new string ('x', 10000);
      Assert.That (EncryptString.Decrypt (EncryptString.Encrypt (plain, "pass"), "pass"), Is.EqualTo (plain));
    }
  }
}
