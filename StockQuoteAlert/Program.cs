using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Text.Json;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Debug()
    .Enrich.FromLogContext()
    .WriteTo.Console(
        outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .WriteTo.File(
        Path.Combine(AppContext.BaseDirectory, "logs", "app-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 7,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}")   
    .CreateLogger();

try
{
    return await ExecutarAsync(args);
}
catch (Exception ex)
{
    Log.Fatal(ex, "Erro fatal não tratado.");
    return 1;
}
finally
{
    Log.Information("Log finalizado.");
    await Log.CloseAndFlushAsync();
}

async Task<int> ExecutarAsync(string[] args)
{
    Log.Information("Iniciando stock-quote-alert | Diretório: {Diretorio}", AppContext.BaseDirectory);

    // 1. Verifica se foram passados exatamente 3 argumentos
    if (args.Length != 3)
    {
        Log.Warning("Número incorreto de parâmetros ({Qtd}). Uso: stock-quote-alert PETR4 22.67 22.59", args.Length);
        Console.WriteLine("Número incorreto de parâmetros. Uso: stock-quote-alert PETR4 22.67 22.59");
        return 1;
    }

    // 2. Lê e normaliza o código do ativo
    string ativo = args[0].Trim().ToUpperInvariant();
    if (string.IsNullOrWhiteSpace(ativo))
    {
        Log.Warning("Código do ativo vazio.");
        Console.WriteLine("Erro: o código do ativo não pode ser vazio.");
        return 1;
    }

    // 3. Converte os preços aceitando ponto ou vírgula
    string vendaTexto = args[1].Replace(',', '.');
    if (!decimal.TryParse(vendaTexto, CultureInfo.InvariantCulture, out decimal precoVenda) || precoVenda <= 0)
    {
        Log.Warning("Preço de venda inválido: {Valor}", args[1]);
        Console.WriteLine($"Erro: preço de venda inválido ({args[1]}).");
        return 1;
    }

    string compraTexto = args[2].Replace(',', '.');
    if (!decimal.TryParse(compraTexto, CultureInfo.InvariantCulture, out decimal precoCompra) || precoCompra <= 0)
    {
        Log.Warning("Preço de compra inválido: {Valor}", args[2]);
        Console.WriteLine($"Erro: preço de compra inválido ({args[2]}).");
        return 1;
    }

    // 4. Garante que a compra é menor que a venda
    if (precoCompra >= precoVenda)
    {
        Log.Warning("Preço de compra ({Compra}) deve ser menor que o de venda ({Venda}).", precoCompra, precoVenda);
        Console.WriteLine($"Erro: o preço de compra ({precoCompra:F2}) deve ser menor que o de venda ({precoVenda:F2}).");
        return 1;
    }

    // 5. Carrega e valida a configuração
    Config config;
    try
    {
        string caminhoConfig = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        Log.Debug("Carregando configuração de {Caminho}", caminhoConfig);

        if (!File.Exists(caminhoConfig))
        {
            Log.Error("Arquivo de configuração não encontrado: {Caminho}", caminhoConfig);
            Console.WriteLine($"Erro: arquivo de configuração não encontrado ({caminhoConfig}).");
            return 1;
        }

        string jsonConfig = await File.ReadAllTextAsync(caminhoConfig);
        config = JsonSerializer.Deserialize<Config>(jsonConfig)
            ?? throw new JsonException("Configuração vazia ou inválida.");

        if (!ValidarConfig(config, out string erroConfig))
        {
            Log.Error("Configuração inválida: {Erro}", erroConfig);
            Console.WriteLine($"Erro: configuração inválida — {erroConfig}");
            return 1;
        }
    }
    catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
    {
        Log.Error(ex, "Falha ao carregar a configuração.");
        Console.WriteLine($"Erro: falha ao carregar a configuração — {ex.Message}");
        return 1;
    }

    Log.Information("Configuração carregada | Destinatário: {Destino} | SMTP: {Host}:{Port} | RepeatAlert: {Repeat} | Intervalo: {Intervalo}s",
        config.EmailDestino, config.SmtpHost, config.SmtpPort, config.RepeatAlert, config.IntervaloSegundos);

    // CancellationTokenSource para finalizar o programa e escrever no log
    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        Log.Information("Ctrl+C recebido. Encerrando monitoramento...");
        cts.Cancel();
    };

    // configuração cliente http
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");

    Log.Information("Monitorando {Ativo} | Venda > R${Venda:F2} | Compra < R${Compra:F2} | Intervalo {Intervalo}s",
        ativo, precoVenda, precoCompra, config.IntervaloSegundos);

    // armazenamento do alerta anterior para evitar repetir alerta
    TipoAlerta ultimoAlerta = TipoAlerta.Neutro;
    int ciclo = 0;

    // Loop de verificação de preço e emissao de alerta
    while (!cts.Token.IsCancellationRequested)
    {
        ciclo++;
        Log.Information("Ciclo #{Ciclo} iniciado.", ciclo);

        try
        {
            decimal precoAtual = await BuscarCotacaoAsync(http, ativo, cts.Token);
            Log.Information("Cotação atual de {Ativo}: R$ {Preco:F2}", ativo, precoAtual);

            TipoAlerta tipo = Classificar(precoAtual,precoVenda,precoCompra);

            if (tipo == TipoAlerta.Neutro)
            {
                if(ultimoAlerta != TipoAlerta.Neutro)
                    Log.Information("Cotação voltou para a faixa neutra");
                ultimoAlerta = TipoAlerta.Neutro;
            }
            else if (ultimoAlerta != tipo || config.RepeatAlert)
            {
                decimal alvo = tipo == TipoAlerta.Venda ? precoVenda : precoCompra;

                var (assunto, corpo) = MontarMensagem(tipo, ativo, precoAtual, precoVenda, precoCompra);
                try
                {
                    await EnviarEmailAsync(config, assunto, corpo);
                    ultimoAlerta = tipo;
                    Log.Information("Alerta {Tipo} disparado: R$ {Preco:F2} | alvo R$ {Alvo:F2}.", tipo, precoAtual, alvo);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Falha ao enviar e-mail de {Tipo} para {Destino}.", tipo, config.EmailDestino);
                }
            }
            else
            {
                Log.Debug("Alerta {Tipo} já disparado",tipo);
            }
        }
        catch (OperationCanceledException) when (cts.Token.IsCancellationRequested)
        {
            Log.Information("Monitoramento interrompido pelo usuário.");
            break;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Falha ao verificar a cotação de {Ativo}. Nova tentativa no próximo ciclo.", ativo);
        }

        if (!cts.Token.IsCancellationRequested)
        {
            Log.Information("Próxima verificação em {Intervalo}s.", config.IntervaloSegundos);
        }

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(config.IntervaloSegundos), cts.Token);
        }
        catch (OperationCanceledException)
        {
            break;
        }
    }

    Log.Information("Fim do programa.");
    return 0;
}

TipoAlerta Classificar(decimal preco, decimal limiteVenda, decimal limiteCompra) =>
     preco > limiteVenda  ? TipoAlerta.Venda
    :preco < limiteCompra ? TipoAlerta.Compra
    :                       TipoAlerta.Neutro;

(string assunto, string corpo) MontarMensagem(
    TipoAlerta tipo, string ativo, decimal preco, decimal venda, decimal compra) => tipo switch
{
    TipoAlerta.Venda => (
        $"[Alerta VENDA] {ativo} atingiu R$ {preco:F2}",
        $"O ativo {ativo} está cotado a R$ {preco:F2} (acima do alvo de venda R$ {venda:F2})."),
    TipoAlerta.Compra => (
        $"[Alerta COMPRA] {ativo} caiu para R$ {preco:F2}",
        $"O ativo {ativo} está cotado a R$ {preco:F2} (abaixo do alvo de compra R$ {compra:F2}).\nRecomenda-se avaliar a COMPRA."),
    _ => ("", "")
};

bool ValidarConfig(Config cfg, out string erro)
{
    if (string.IsNullOrWhiteSpace(cfg.EmailDestino))
    {
        erro = "EmailDestino não configurado.";
        return false;
    }
    if (string.IsNullOrWhiteSpace(cfg.SmtpHost))
    {
        erro = "SmtpHost não configurado.";
        return false;
    }
    if (string.IsNullOrWhiteSpace(cfg.EmailRemetente))
    {
        erro = "EmailRemetente não configurado.";
        return false;
    }
    if (cfg.SmtpPort <= 0)
    {
        erro = "SmtpPort inválido.";
        return false;
    }
    if (cfg.IntervaloSegundos <= 0)
    {
        erro = "IntervaloSegundos deve ser maior que zero.";
        return false;
    }
    
    bool temUsuario = !string.IsNullOrWhiteSpace(cfg.SmtpUsuario);
    bool temSenha   = !string.IsNullOrWhiteSpace(cfg.SmtpSenha);

    if (temUsuario != temSenha)
    {
        erro = "SmtpUsuario e SmtpSenha devem ser preenchidos juntos (ou ambos vazios para servidor sem autenticação).";
        return false;
    }

    erro = "";
    return true;
}

async Task<decimal> BuscarCotacaoAsync(HttpClient httpClient, string ticker, CancellationToken ct)
{
    string simbolo = ticker.Contains('.') ? ticker : $"{ticker}.SA";

    try
    {
        decimal preco = await ConsultarYahooAsync(httpClient, simbolo, ct);
        Log.Information("Cotação de {Ticker} obtida via Yahoo Finance.", ticker);
        return preco;
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested)
    {
        throw;
    }
    catch (Exception ex)
    {
        Log.Warning(ex, "Falha ao consultar {Ticker} no Yahoo Finance. Tentando plano B (Brapi).", ticker);
    }

    string simboloBrapi = ticker.EndsWith(".SA") ? ticker[..^3] : ticker;

    try
    {
        decimal preco = await ConsultarBrapiAsync(httpClient, simboloBrapi, ct);
        Log.Information("Cotação de {Ticker} obtida via Brapi (plano B).", ticker);
        return preco;
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested)
    {
        throw;
    }
    catch (Exception ex)
    {
        Log.Error(ex, "Falha ao consultar {Ticker} tanto no Yahoo Finance quanto na Brapi.", ticker);
        throw;
    }
}

async Task<decimal> ConsultarYahooAsync(HttpClient httpClient, string simbolo, CancellationToken ct)
{
    string url = $"https://query1.finance.yahoo.com/v8/finance/chart/{simbolo}?interval=1m&range=1d";
    Log.Debug("GET {Url}", url);

    var cronometro = Stopwatch.StartNew();
    string json = await httpClient.GetStringAsync(url, ct);
    cronometro.Stop();
    Log.Debug("Yahoo respondeu {Chars} chars em {Elapsed} ms.", json.Length, cronometro.ElapsedMilliseconds);

    using var doc = JsonDocument.Parse(json);
    return doc.RootElement
        .GetProperty("chart")
        .GetProperty("result")[0]
        .GetProperty("meta")
        .GetProperty("regularMarketPrice")
        .GetDecimal();
}

async Task<decimal> ConsultarBrapiAsync(HttpClient httpClient, string simbolo, CancellationToken ct)
{
    string url = $"https://brapi.dev/api/quote/{simbolo}";
    Log.Debug("GET {Url}", url);

    var cronometro = Stopwatch.StartNew();
    string json = await httpClient.GetStringAsync(url, ct);
    cronometro.Stop();
    Log.Debug("Brapi respondeu {Chars} chars em {Elapsed} ms.", json.Length, cronometro.ElapsedMilliseconds);

    using var doc = JsonDocument.Parse(json);
    return doc.RootElement
        .GetProperty("results")[0]
        .GetProperty("regularMarketPrice")
        .GetDecimal();
}

async Task EnviarEmailAsync(Config cfg, string assunto, string corpo)
{
    using var mensagem = new MailMessage(cfg.EmailRemetente, cfg.EmailDestino, assunto, corpo);
    using var smtp = new SmtpClient(cfg.SmtpHost, cfg.SmtpPort)
    {
        EnableSsl = cfg.SmtpEnableSsl
    };

    if (!string.IsNullOrWhiteSpace(cfg.SmtpUsuario))
    {
        smtp.Credentials = new NetworkCredential(cfg.SmtpUsuario, cfg.SmtpSenha);
    }

    Log.Information("Enviando e-mail para {Destino} | Assunto: {Assunto}", cfg.EmailDestino, assunto);

    var cronometro = Stopwatch.StartNew();
    await smtp.SendMailAsync(mensagem);
    cronometro.Stop();
    Log.Information("E-mail enviado para {Destino} em {Elapsed} ms.", cfg.EmailDestino, cronometro.ElapsedMilliseconds);
}

enum TipoAlerta {Neutro,Compra,Venda}

class Config
{
    public string EmailDestino { get; set; } = "";
    public int IntervaloSegundos { get; set; } = 30;
    public string SmtpHost { get; set; } = "";
    public int SmtpPort { get; set; } = 587;
    public bool SmtpEnableSsl { get; set; } = true;
    public string SmtpUsuario { get; set; } = "";
    public string SmtpSenha { get; set; } = "";
    public string EmailRemetente { get; set; } = "";
    public bool RepeatAlert { get; set; } = false;
}
