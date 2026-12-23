using System;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ShikshaMitra;

internal static class SharedDataProtection
{
	internal static void Configure(IServiceCollection services, IConfiguration configuration)
	{
		var builder = services.AddDataProtection();
		var folder = configuration["DataProtection:SharedDirectory"];
		var certificate = configuration["DataProtection:CertificatePath"];
		var application = configuration["DataProtection:ApplicationName"];
		if (folder == null && certificate == null && application == null) return;

		if (string.IsNullOrWhiteSpace(application) || string.IsNullOrWhiteSpace(folder) ||
			!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder) ||
			string.IsNullOrWhiteSpace(certificate) || !Path.IsPathFullyQualified(certificate))
			throw new InvalidOperationException("Shared data protection requires an application name, existing shared directory and absolute certificate path.");

		var encryptionCertificate = X509CertificateLoader.LoadPkcs12FromFile(certificate,
			configuration["DataProtection:CertificatePassword"], X509KeyStorageFlags.EphemeralKeySet);
		if (!encryptionCertificate.HasPrivateKey)
			throw new InvalidOperationException("The data protection certificate requires its private key.");

		builder.SetApplicationName(application)
			.PersistKeysToFileSystem(new DirectoryInfo(folder))
			.ProtectKeysWithCertificate(encryptionCertificate)
			.UnprotectKeysWithAnyCertificate(encryptionCertificate);
	}
}
