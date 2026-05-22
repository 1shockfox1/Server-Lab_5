using Grpc.Core;
using Filetransfer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;




var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("https://localhost:5054");
builder.Services.AddGrpc();
var app = builder.Build();
app.MapGrpcService<MyFileTransferService>();
app.Run();


public class MyFileTransferService : FileTransferService.FileTransferServiceBase
{
    public override async Task Upload(
        IAsyncStreamReader<Chunk> requestStream,
        IServerStreamWriter<Progress> responseStream,
        ServerCallContext context)
    {
        string? filePath = null;
        FileStream? fs = null;
        long total = 0, received = 0;
        string expectedHash = "";
        int chunks = 0;

        try
        {
            await foreach (var chunk in requestStream.ReadAllAsync())
            {
                if (chunks == 0)
                {
                    total = chunk.TotalSize;
                    filePath = Path.Combine("received", chunk.FileName);
                    Directory.CreateDirectory("received");
                    fs = File.Create(filePath);
                    Console.WriteLine($" Получаю: {chunk.FileName} ({total} байт)");
                }

                if (chunk.Data.Length > 0)
                {
                    await fs!.WriteAsync(chunk.Data.Memory);
                    received += chunk.Data.Length;
                }

                chunks++;

                if (chunks % 5 == 0 || chunk.IsLast)
                {
                    await responseStream.WriteAsync(new Progress
                    {
                        Received = received,
                        Percent = Math.Round((double)received / total * 100, 1),
                        Done = chunk.IsLast
                    });
                    Console.WriteLine($"   Прогресс: {received}/{total} ({Math.Round((double)received / total * 100, 1)}%)");
                }

                if (chunk.IsLast)
                {
                    expectedHash = chunk.Hash;
                    break;
                }
            }

            await fs!.FlushAsync();
            fs.Close();

            bool hashOk = false;
            using (var sha = SHA256.Create())
            using (var s = File.OpenRead(filePath!))
            {
                var realHash = Convert.ToHexString(sha.ComputeHash(s)).ToLower();
                hashOk = realHash == expectedHash;
                if (hashOk)
                    Console.WriteLine($" Хеш верный: {realHash}");
                else
                {
                    Console.WriteLine($" Хеш не совпал!");
                    Console.WriteLine($"   Ожидался: {expectedHash}");
                    Console.WriteLine($"   Получен:  {realHash}");
                    File.Delete(filePath!);
                }
            }

            await responseStream.WriteAsync(new Progress
            {
                Received = received,
                Percent = 100,
                Done = true,
                HashOk = hashOk
            });
        }
        catch (Exception ex)
        {
            Console.WriteLine($" Ошибка: {ex.Message}");
            fs?.Close();
            if (filePath != null && File.Exists(filePath)) File.Delete(filePath);
        }
    }
}