# Stock Quote Alert


Aplicação de console em C# para monitoramento de ativo da B3 e envio de alerta em e-mail quando preço cruzar limite de venda ou compra fornecidos pelo usuário

## Como funciona

Dado um ativo e dois preços de referência:

- Preço **acima** do limite de venda → e-mail aconselhando **VENDA**
- Preço **abaixo** do limite de compra → e-mail aconselhando **COMPRA**
- Preço entre os dois limites → nenhum alerta (faixa neutra)

O programa consulta a cotação a cada N segundos enquanto estiver rodando, e pode ser encerrado
com `Ctrl+C`.

## Requisitos

- [.NET SDK 10.0](https://dotnet.microsoft.com/download) ou superior

## Configuração

O programa lê um arquivo `appsettings.json` do mesmo diretório do executável. Para rodar, copie o `appsettings.json.example` e preencha com suas informações:

```bash
cp StockQuoteAlert/appsettings.json.example StockQuoteAlert/appsettings.json
```

Depois edite o arquivo:

```json
{
  "EmailDestino": "destinatario@exemplo.com",
  "IntervaloSegundos": 30,
  "SmtpHost": "smtp.exemplo.com",
  "SmtpPort": 587,
  "SmtpEnableSsl": true,
  "SmtpUsuario": "seu-usuario-smtp",
  "SmtpSenha": "sua-senha-smtp",
  "EmailRemetente": "remetente@exemplo.com",
  "RepeatAlert": false
}
```

| Campo | Descrição | Padrão |
| --- | --- | --- |
| `EmailDestino` | Destinatário dos alertas | — (obrigatório) |
| `EmailRemetente` | Remetente das mensagens | — (obrigatório) |
| `SmtpHost` | Servidor SMTP | — (obrigatório) |
| `SmtpPort` | Porta do servidor SMTP | `587` |
| `SmtpEnableSsl` | Usa conexão TLS | `true` |
| `SmtpUsuario` / `SmtpSenha` | Credenciais de autenticação | vazio |
| `IntervaloSegundos` | Intervalo entre verificações | `30` |
| `RepeatAlert` | Se `true`, reenvia o alerta a cada ciclo enquanto o preço estiver fora da faixa | `false` |


## Executando

```bash
cd StockQuoteAlert
dotnet run -- PETR4 22.67 22.59
```

Os três parâmetros são, nesta ordem: **ativo**, **preço de venda** e **preço de compra**.
Preços aceitam ponto ou vírgula como separador decimal (`22.67` ou `22,67`).

Exemplo de saída:

```
[14:32:01 INF] Iniciando stock-quote-alert | Diretório: /app/StockQuoteAlert/bin/Debug/net10.0/
[14:32:01 INF] Monitorando PETR4 | Venda > R$22.67 | Compra < R$22.59 | Intervalo 30s
[14:32:02 INF] Ciclo #1 iniciado.
[14:32:02 INF] Cotação atual de PETR4: R$ 22.71
[14:32:02 INF] Alerta Venda disparado: R$ 22.71 | alvo R$ 22.67
[14:32:02 INF] E-mail enviado para destinatario@exemplo.com em 843 ms.
```

## Logs

Os logs saem em dois destinos simultaneamente:

- **Console** — nível `Debug` e acima
- **Arquivo** — `logs/app-AAAAMMDD.log`, ao lado do executável, com retenção de 7 dias

O caminho é resolvido a partir do diretório do executável (`AppContext.BaseDirectory`), então o
arquivo é sempre criado no mesmo lugar, independente de onde o comando for chamado.

## Estrutura

```
DesafioInoa.sln                    # Solução — permite build/test da raiz do repositório
StockQuoteAlert/
├── Program.cs                   # Fluxo principal: parsing, loop de monitoramento, orquestração
├── appsettings.json.example     # Modelo de configuração (copiar para appsettings.json)
└── StockQuoteAlert.csproj
```

## Decisões técnicas

**Fonte da cotação.** Foi escolhida a **Yahoo Finance**, por possuir bons limites de uso e não requerer cadastro. De fallback foi utilizado **Brapi**, que também não necessita cadastro.

**Resiliência do loop.** O programa não é derrubado por falhas da rede ou das APIs — as falhas são registradas nos logs e o loop continua.

**Cancelamento.** `Ctrl+C` cancela um `CancellationToken` que atravessa as requisições HTTP, então
o programa encerra imediatamente mesmo no meio de uma chamada — sem esperar o timeout de 30s.
O tratamento distingue o cancelamento do usuário de um timeout da própria requisição.

**Controle de alertas repetidos.** Só envia alertas quando o valor ultrapassa algum dos limites, não repetindo se permanecer na mesma faixa. `RepeatAlert: true` permite repetir o alerta caso o usuário deseje.

**Validação antecipada.** Argumentos e config são validados antes de tentar rodar o programa.

**SMTP.** Foi usado o `SmtpClient` nativo de `System.Net.Mail` para envio de e-mail.

**Logging.** [Serilog](https://serilog.net) com sinks de console e arquivo, incluindo rotação
diária e retenção configurável. Nenhuma credencial é registrada em log.

## Uso de IA

IA foi utilizada na elaboração do projeto: fornecendo apoio para criação do código; utilizado como ferramenta de busca para descobrir quais as opções para executar as tarefas(Ex.:logs,envio de e-mail, API para checagem de preço); validação do código e sugestões de melhora. 
