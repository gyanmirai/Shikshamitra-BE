using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.BlobStoring;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Students.Records;

// Store blobs outside the application transaction to prove that a database rollback
// cannot conceal premature deletion when storage is unavailable.
public sealed class StudentPhotoReplacementApiFactory : ShikshaMitraApiTestFactory
{
	private readonly ConcurrentDictionary<string, byte[]> files = new();
	private readonly IBlobContainer blobs = Substitute.For<IBlobContainer>();
	private int failNextPhotoSave;
	public StudentPhotoReferenceFailure ReferenceFailure { get; } = new();
	public int FailedPhotoSaves { get; private set; }
	public void FailNextPhotoSave() => Interlocked.Exchange(ref failNextPhotoSave, 1);
	public byte[] ReadStoredPhoto(string name) => files[name];

	public StudentPhotoReplacementApiFactory()
	{
		blobs.SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(async call =>
		{
			var name = call.ArgAt<string>(0);
			if (name.StartsWith("student-photos/", StringComparison.Ordinal) && Interlocked.Exchange(ref failNextPhotoSave, 0) == 1)
			{
				FailedPhotoSaves++;
				throw new IOException("Synthetic photo storage write failure.");
			}
			using var content = new MemoryStream();
			await call.ArgAt<Stream>(1).CopyToAsync(content);
			if (call.ArgAt<bool>(2)) files[name] = content.ToArray();
			else if (!files.TryAdd(name, content.ToArray())) throw new IOException("Photo blob already exists.");
		});
		blobs.DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
			Task.FromResult(files.TryRemove(call.ArgAt<string>(0), out _)));
		blobs.ExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
			Task.FromResult(files.ContainsKey(call.ArgAt<string>(0))));
		blobs.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
			Task.FromResult<Stream>(files.TryGetValue(call.ArgAt<string>(0), out var content) ? new MemoryStream(content) : throw new FileNotFoundException()));
		blobs.GetOrNullAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
			Task.FromResult<Stream?>(files.TryGetValue(call.ArgAt<string>(0), out var content) ? new MemoryStream(content) : null));
	}

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.ConfigureServices(services => services.Configure<AbpDbContextOptions>(options => options.PreConfigure(context =>
			context.DbContextOptions.AddInterceptors(ReferenceFailure))));
		builder.ConfigureTestServices(services =>
		{
			services.RemoveAll<IBlobContainer>();
			services.AddSingleton(blobs);
		});
	}
}

public sealed class StudentPhotoReferenceFailure : SaveChangesInterceptor
{
	public Guid? StudentId { get; set; }
	public int Attempts { get; private set; }
	public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
		InterceptionResult<int> result, CancellationToken cancellationToken = default)
	{
		if (StudentId.HasValue && eventData.Context != null)
			foreach (var entry in eventData.Context.ChangeTracker.Entries<Student>())
				if (entry.Entity.Id == StudentId && entry.State == EntityState.Modified && entry.Property(x => x.PhotoBlobName).IsModified)
				{
					Attempts++;
					StudentId = null;
					throw new DbUpdateException("Synthetic photo reference persistence failure.");
				}
		return base.SavingChangesAsync(eventData, result, cancellationToken);
	}
}

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Students)]
public sealed class StudentPhotoReplacementApi_Tests(StudentPhotoReplacementApiFactory factory)
	: ShikshaMitraApiTestBase(factory), IClassFixture<StudentPhotoReplacementApiFactory>
{
	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Replacing_student_photo_preserves_previous_bytes_after_storage_and_database_failures()
	{
		var studentId = await StudentPhotoReplacementFixture.SeedRegistrationAsync(factory);
		var route = $"/api/students/records/{studentId}/photo";
		var original = StudentPhotoReplacementFixture.Original;
		var replacement = StudentPhotoReplacementFixture.Replacement;
		using var initialUpload = await StudentPhotoReplacementFixture.UploadAsync(Client, route, original);
		initialUpload.StatusCode.ShouldBe(HttpStatusCode.OK, await initialUpload.Content.ReadAsStringAsync());
		var originalBlobName = await StudentPhotoReplacementFixture.ReadPhotoNameAsync(factory, studentId);
		originalBlobName.ShouldNotBeNullOrWhiteSpace();
		(await Client.GetByteArrayAsync(route)).ShouldBe(original);

		factory.FailNextPhotoSave();
		using var failedUpload = await StudentPhotoReplacementFixture.UploadAsync(Client, route, replacement);
		failedUpload.IsSuccessStatusCode.ShouldBeFalse();
		factory.FailedPhotoSaves.ShouldBe(1);
		(await StudentPhotoReplacementFixture.ReadPhotoNameAsync(factory, studentId)).ShouldBe(originalBlobName);
		(await Client.GetByteArrayAsync(route)).ShouldBe(original);

		factory.ReferenceFailure.StudentId = studentId;
		using var failedUpdate = await StudentPhotoReplacementFixture.UploadAsync(Client, route, replacement);
		failedUpdate.IsSuccessStatusCode.ShouldBeFalse();
		factory.ReferenceFailure.Attempts.ShouldBe(1);
		(await StudentPhotoReplacementFixture.ReadPhotoNameAsync(factory, studentId)).ShouldBe(originalBlobName);
		(await Client.GetByteArrayAsync(route)).ShouldBe(original);

		using var successfulRetry = await StudentPhotoReplacementFixture.UploadAsync(Client, route, replacement);
		successfulRetry.StatusCode.ShouldBe(HttpStatusCode.OK, await successfulRetry.Content.ReadAsStringAsync());
		var result = (await successfulRetry.Content.ReadFromJsonAsync<StudentPhotoUploadResultDto>(JsonOptions))!;
		result.HasPhoto.ShouldBeTrue(); result.PhotoUrl.ShouldBe(route);
		(await StudentPhotoReplacementFixture.ReadPhotoNameAsync(factory, studentId)).ShouldNotBe(originalBlobName);
		(await Client.GetByteArrayAsync(route)).ShouldBe(replacement);
		// Issued ID cards and existing Records photo history can still refer to the previous asset.
		factory.ReadStoredPhoto(originalBlobName!).ShouldBe(original);
	}
}

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Students)]
public sealed class StudentPhotoReplacementDatabaseApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Current_database_blob_provider_saves_replacement_and_retains_previous_photo()
	{
		var studentId = await StudentPhotoReplacementFixture.SeedRegistrationAsync(Factory);
		var route = $"/api/students/records/{studentId}/photo";
		using var first = await StudentPhotoReplacementFixture.UploadAsync(Client, route, StudentPhotoReplacementFixture.Original);
		first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
		var oldName = await StudentPhotoReplacementFixture.ReadPhotoNameAsync(Factory, studentId);
		using var invalid = await StudentPhotoReplacementFixture.UploadAsync(Client, route, [1, 2, 3]);
		invalid.IsSuccessStatusCode.ShouldBeFalse();
		(await Client.GetByteArrayAsync(route)).ShouldBe(StudentPhotoReplacementFixture.Original);
		using var second = await StudentPhotoReplacementFixture.UploadAsync(Client, route, StudentPhotoReplacementFixture.Replacement);
		second.StatusCode.ShouldBe(HttpStatusCode.OK, await second.Content.ReadAsStringAsync());
		(await StudentPhotoReplacementFixture.ReadPhotoNameAsync(Factory, studentId)).ShouldNotBe(oldName);
		(await Client.GetByteArrayAsync(route)).ShouldBe(StudentPhotoReplacementFixture.Replacement);
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		var blobs = scope.ServiceProvider.GetRequiredService<IBlobContainer>();
		(await blobs.GetAllBytesAsync(oldName!)).ShouldBe(StudentPhotoReplacementFixture.Original);
	}
}

internal static class StudentPhotoReplacementFixture
{
	public static byte[] Original => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
	public static byte[] Replacement => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=");
	public static async Task<Guid> SeedRegistrationAsync(ShikshaMitraApiTestFactory factory)
	{
		using var scope = factory.Services.CreateScope();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var work = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(new AbpUnitOfWorkOptions(), requiresNew: true);
		var student = new Student(Guid.NewGuid(), tenantId, "Photo", null, "Replacement", factory.SeededAcademicYearId,
			factory.SeededBoardId, factory.SeededMediumId, factory.SeededMediumStageId, factory.SeededStandardId,
			factory.SeededDivisionId, status: StudentLifeCycleStatusEnum.Registration);
		await scope.ServiceProvider.GetRequiredService<IStudentRepository>().InsertAsync(student, true);
		await work.CompleteAsync();
		return student.Id;
	}

	public static async Task<string?> ReadPhotoNameAsync(ShikshaMitraApiTestFactory factory, Guid studentId)
	{
		using var scope = factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var work = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(new AbpUnitOfWorkOptions(), requiresNew: true);
		var query = await scope.ServiceProvider.GetRequiredService<IStudentRepository>().GetQueryableWithoutAutoIncludesAsync();
		var name = await scope.ServiceProvider.GetRequiredService<IAsyncQueryableExecuter>().SingleAsync(
			query.Where(student => student.Id == studentId).Select(student => student.PhotoBlobName));
		await work.CompleteAsync();
		return name;
	}

	public static async Task<HttpResponseMessage> UploadAsync(HttpClient client, string route, byte[] bytes)
	{
		using var content = new MultipartFormDataContent();
		using var file = new ByteArrayContent(bytes);
		file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
		content.Add(file, "file", "student.png");
		return await client.PostAsync(route, content);
	}
}
