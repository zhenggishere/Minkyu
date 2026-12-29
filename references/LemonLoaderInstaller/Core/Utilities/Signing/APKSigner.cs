using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.OpenSsl;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;
using System.Security.Cryptography;
using System.Text;
using System.IO;
using System;
using System.Linq;
using System.Collections.Generic;

namespace MelonLoader.Installer.Core.Utilities.Signing
{
    public class APKSigner
    {
        private X509Certificate _xCert;
        private AsymmetricKeyParameter _privateKey;
        private readonly SHA256 _sha;

        private readonly IPatchLogger _logger;

        public APKSigner(string pemData, IPatchLogger patchLogger)
        {
            _sha = SHA256.Create();
            _logger = patchLogger;

            (_xCert, _privateKey) = LoadCerts(pemData);
        }

        private (X509Certificate, AsymmetricKeyParameter) LoadCerts(string pemData)
        {
            _logger.Log("Reading certificates");
            X509Certificate? certificate = null;
            AsymmetricKeyParameter? privateKey = null;

            using (var reader = new StringReader(pemData))
            {

                var pemReader = new PemReader(reader);
                object? pemObject;
                while ((pemObject = pemReader.ReadObject()) != null)
                {
                    certificate ??= pemObject as X509Certificate;
                    privateKey ??= (pemObject as AsymmetricCipherKeyPair)?.Private;
                }
            }

            if (certificate == null)
                throw new System.Security.SecurityException("Certificate could not be loaded from PEM data.");

            if (privateKey == null)
                throw new System.Security.SecurityException("Private Key could not be loaded from PEM data.");
            return (certificate, privateKey);
        }

        public void Sign(string apkPath)
        {

            _logger.Log("Aligning");
            APKAligner.AlignApk(apkPath);

            _logger.Log("Signing with V2");
            SignV2(apkPath);

            _logger.Log("Done");
        }

        #region V2

        private const long MaxZip32Value = 0xFFFFFFFEL;

        private void SignV2(string path)
        {
            string tempPath = path + ".sign." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (FileStream fs = new(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (FileMemory memory = new(fs))
                using (FileStream outFs = new(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (FileMemory outMemory = new(outFs))
                {
                    var eocdPosition = EndOfCentralDirectory.FindPosition(memory);
                    memory.Position = eocdPosition;
                    EndOfCentralDirectory eocd = new(memory);
                    if (eocd.OffsetOfCD == uint.MaxValue || eocd.SizeOfCD == uint.MaxValue)
                        throw new InvalidDataException("ZIP64 APKs are not supported by this signer.");

                    long cd = eocd.OffsetOfCD;
                    var section1 = GetSectionDigests(fs, 0, cd);
                    var section3 = GetSectionDigests(fs, cd, eocdPosition);
                    var section4 = GetSectionDigests(fs, eocdPosition, fs.Length);

                    int totalChunks = section1.Count + section3.Count + section4.Count;
                    byte[] topLevel = new byte[1 + 4 + totalChunks * 32];
                    topLevel[0] = 0x5a;
                    BitConverter.TryWriteBytes(topLevel.AsSpan(1, 4), (uint)totalChunks);
                    int offset = 5;
                    foreach (var chunk in section1) { Buffer.BlockCopy(chunk, 0, topLevel, offset, chunk.Length); offset += chunk.Length; }
                    foreach (var chunk in section3) { Buffer.BlockCopy(chunk, 0, topLevel, offset, chunk.Length); offset += chunk.Length; }
                    foreach (var chunk in section4) { Buffer.BlockCopy(chunk, 0, topLevel, offset, chunk.Length); offset += chunk.Length; }
                    var digest = _sha.ComputeHash(topLevel, 0, offset);

                    uint algorithm = 0x0103;

                    APKSignatureSchemeV2 block = new();
                    APKSignatureSchemeV2.Signer signer = new();

                    using MemoryStream signedDataMs = new();
                    using FileMemory memorySignedData = new(signedDataMs);
                    var signedData = new APKSignatureSchemeV2.Signer.BlockSignedData();
                    signedData.Digests.Add(new APKSignatureSchemeV2.Signer.BlockSignedData.Digest(algorithm, digest));

                    signedData.Certificates.Add(_xCert.GetEncoded());

                    signedData.Write(memorySignedData);
                    signer.SignedData = signedDataMs.ToArray();

                    ISigner signerType = SignerUtilities.GetSigner("SHA256WithRSA");
                    signerType.Init(true, _privateKey);
                    signerType.BlockUpdate(signer.SignedData, 0, signer.SignedData.Length);

                    signer.Signatures.Add(new APKSignatureSchemeV2.Signer.BlockSignature(algorithm, signerType.GenerateSignature()));
                    signer.PublicKey = _xCert.CertificateStructure.SubjectPublicKeyInfo.GetDerEncoded();
                    block.Signers.Add(signer);

                    APKSigningBlock signingBlock = new();
                    signingBlock.Values.Add(block.ToIDValuePair());

                    memory.Position = 0;
                    memory.CopyTo(outMemory, cd);
                    signingBlock.Write(outMemory);
                    if (outMemory.Position > MaxZip32Value)
                        throw new InvalidDataException("APK exceeds this signer's supported ZIP size.");
                    eocd.OffsetOfCD = (uint)outMemory.Position;
                    memory.Position = cd;
                    memory.CopyTo(outMemory, eocdPosition - cd);
                    eocd.Write(outMemory);
                    outFs.Flush();
                }

                File.Move(tempPath, path, true);
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }

        private List<byte[]> GetSectionDigests(FileStream fs, long startOffset, long endOffset)
        {
            var digests = new List<byte[]>();
            const int chunkSize = 1024 * 1024;
            byte[] bytes = new byte[1 + 4 + chunkSize];
            bytes[0] = 0xa5;
            for (long i = startOffset; i < endOffset; i += chunkSize)
            {
                fs.Position = i;
                int size = (int)Math.Min(endOffset - i, chunkSize);
                BitConverter.TryWriteBytes(bytes.AsSpan(1, 4), (uint)size);
                fs.ReadExactly(bytes, 5, size);
                digests.Add(_sha.ComputeHash(bytes, 0, 5 + size));
            }
            return digests;
        }

        #endregion
    }
}
