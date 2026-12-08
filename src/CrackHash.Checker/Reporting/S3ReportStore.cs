using System.Text;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace CrackHash.Checker.Reporting;

/// <summary>Stores reports in Yandex Object Storage (S3 API). The student gets a time-limited link, never the key.</summary>
public sealed class S3ReportStore(string accessKey, string secretKey, string bucket, string endpoint = "https://storage.yandexcloud.net")
{
    public static S3ReportStore? FromEnvironment()
    {
        var access = System.Environment.GetEnvironmentVariable("S3_ACCESS_KEY");
        var secret = System.Environment.GetEnvironmentVariable("S3_SECRET_KEY");
        var bucket = System.Environment.GetEnvironmentVariable("S3_BUCKET");
        return string.IsNullOrEmpty(access) || string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(bucket)
            ? null
            : new S3ReportStore(access, secret, bucket);
    }

    public async Task<string> UploadAsync(CheckReport report, CancellationToken ct)
    {
        var config = new AmazonS3Config
        {
            ServiceURL = endpoint,
            ForcePathStyle = true,
            AuthenticationRegion = "ru-central1",
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        };
        using var s3 = new AmazonS3Client(new BasicAWSCredentials(accessKey, secretKey), config);
        var prefix = $"reports/{report.Student}/{report.AttemptId}";

        await PutAsync(s3, $"{prefix}/report.json", ReportRenderer.ToJson(report), "application/json", ct);
        await PutAsync(s3, $"{prefix}/report.html", ReportRenderer.ToHtml(report), "text/html; charset=utf-8", ct);

        return await s3.GetPreSignedURLAsync(new GetPreSignedUrlRequest
        {
            BucketName = bucket,
            Key = $"{prefix}/report.html",
            Verb = HttpVerb.GET,
            Expires = DateTime.UtcNow.AddDays(7),
        });
    }

    private async Task PutAsync(AmazonS3Client s3, string key, string body, string contentType, CancellationToken ct)
    {
        await s3.PutObjectAsync(new PutObjectRequest
        {
            BucketName = bucket,
            Key = key,
            ContentType = contentType,
            InputStream = new MemoryStream(Encoding.UTF8.GetBytes(body)),
        }, ct);
    }
}
