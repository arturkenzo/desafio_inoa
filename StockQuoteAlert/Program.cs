using System.Globalization;
using Serilog;
using System.Text.Json;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .WriteTo.File("logs/app-.log", rollingInterval: RollingInterval.Day)
    .CreateLogger();


// 1. Verifica se foram passados exatamente 3 argumentos
if (args.Length != 3)
{
    Console.WriteLine("Número incorreto de parâmetros.");
    return 1;
}

// 2. Lê e normaliza o código do ativo
string ativo = args[0].Trim().ToUpper();
if (string.IsNullOrWhiteSpace(ativo))
{
    Console.WriteLine("Erro: o código do ativo não pode ser vazio.");
    return 1;
}

// 3. Converte os preços aceitando ponto ou vírgula
string vendaTexto = args[1].Replace(',', '.');
if (!decimal.TryParse(vendaTexto, CultureInfo.InvariantCulture, out decimal precoVenda) || precoVenda <= 0)
{
    Console.WriteLine($"Erro: preço de venda inválido ({args[1]}).");
    return 1;
}

string compraTexto = args[2].Replace(',', '.');
if (!decimal.TryParse(compraTexto, CultureInfo.InvariantCulture, out decimal precoCompra) || precoCompra <= 0)
{
    Console.WriteLine($"Erro: preço de compra inválido ({args[2]}).");
    return 1;
}

// 4. Garante que a compra é menor que a venda
if (precoCompra >= precoVenda)
{
    Console.WriteLine($"Erro: o preço de compra ({precoCompra:F2}) deve ser menor que o de venda ({precoVenda:F2}).");
    return 1;
}

using var http = new HttpClient();
http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");

decimal precoAtual = await BuscarCotacaoAsync(http, ativo);
Log.Information("Ativo: {Ativo} | Cotação atual: R$ {Preco:F2} | Venda > {Venda:F2} | Compra < {Compra:F2}",
    ativo, precoAtual, precoVenda, precoCompra);

await Log.CloseAndFlushAsync();
return 0;

async Task<decimal> BuscarCotacaoAsync(HttpClient httpClient, string ticker)
{
    try
    {
        string simbolo = ticker.Contains('.') ? ticker : $"{ticker}.SA";
        string urlYahoo = $"https://query1.finance.yahoo.com/v8/finance/chart/{simbolo}?interval=1m&range=1d";
        string jsonYahoo = await httpClient.GetStringAsync(urlYahoo);

        using var docYahoo = JsonDocument.Parse(jsonYahoo);
        return docYahoo.RootElement
            .GetProperty("chart")
            .GetProperty("result")[0]
            .GetProperty("meta")
            .GetProperty("regularMarketPrice")
            .GetDecimal();
    }
    catch(Exception ex)
    {
        Log.Warning(ex, "Falha ao consultar {Ticker} no Yahoo Fiance. Tentando plano B (Brapi)",ticker);
        string simboloBrapi = ticker.EndsWith(".SA") ? ticker[..^3] : ticker;
        string urlBrapi = $"https://brapi.dev/api/quote/{simboloBrapi}";

        string jsonBrapi = await httpClient.GetStringAsync(urlBrapi);
        using var docBrapi = JsonDocument.Parse(jsonBrapi);

        return docBrapi.RootElement
            .GetProperty("results")[0]
            .GetProperty("regularMarketPrice")
            .GetDecimal();
    }
    
}