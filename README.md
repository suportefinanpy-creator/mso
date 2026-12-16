# MSO — Múltiplos Serviços Organizacionais

Aplicação para organizar clientes e compromissos. O projeto contém uma
API em C#/.NET 10, um serviço opcional de IA em Node.js e um frontend em React,
TypeScript e Vite.

## Requisitos para desenvolvimento local

- .NET 10 SDK (ou SDK posterior com o targeting pack do .NET 10)
- Node.js 20.19+ ou 22.12+
- Docker Desktop com o backend WSL2

O banco de desenvolvimento usa PostgreSQL em container. O Docker Compose
persiste os dados no volume `pgdata`; não remova esse volume para preservar o
banco. A senha fica somente no `.env` local, ignorado pelo Git, e a connection
string da API é guardada em User Secrets.

Os comandos abaixo são para o terminal PowerShell do VS Code, executados a
partir da pasta raiz do projeto.

## 1. Iniciar o PostgreSQL

Na raiz do projeto, gere uma senha local e inicie o banco:

```powershell
Set-Location C:\caminho\para\mso
if (Test-Path .\.env) { throw 'O arquivo .env já existe; não gere outra senha para um volume PostgreSQL existente.' }
$bytes = New-Object byte[] 32
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
$rng.GetBytes($bytes)
$password = [BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant()
$rng.Dispose()
$envText = "DB_PASSWORD=$password"
[System.IO.File]::WriteAllText((Join-Path (Get-Location) '.env'), $envText)
docker compose up -d
docker compose ps
```

Confirme que `postgres` está `healthy` antes de iniciar a API. Não publique a
porta 5432 fora do computador local.

## 2. Configurar e iniciar a API

Configure uma chave JWT e a connection string uma vez, usando User Secrets:

```powershell
Set-Location api\Mso.Api
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$bytes = New-Object byte[] 48
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
$rng.GetBytes($bytes)
$key = [Convert]::ToBase64String($bytes)
$rng.Dispose()
dotnet user-secrets set "Jwt:Key" $key
$dbPassword = (Get-Content ..\..\.env | Where-Object { $_ -like 'DB_PASSWORD=*' }).Substring(12)
$connectionString = "Host=localhost;Port=5432;Database=mso;Username=mso;Password=$dbPassword"
dotnet user-secrets set "ConnectionStrings:Default" $connectionString
$env:DOTNET_ROLL_FORWARD = 'Major'
dotnet tool restore
dotnet ef database update
dotnet run --urls http://localhost:5000
```

`dotnet user-secrets init` só precisa ser executado uma vez. Mantenha esse
terminal aberto. `DOTNET_ROLL_FORWARD=Major` permite executar o target `net10.0` com um runtime
posterior instalado. Em outro terminal:

```powershell
Invoke-RestMethod http://localhost:5000/health
Invoke-RestMethod http://localhost:5000/ready
```

`/health` verifica se o processo está em execução; `/ready` confirma conexão
com o PostgreSQL. As migrações em `api\Mso.Api\Migrations` definem o schema.

## 3. Iniciar o frontend

Com a API em execução, abra outro terminal:

```powershell
Set-Location frontend
npm ci
npm run dev
```

Abra `http://127.0.0.1:5173`, escolha **Criar conta grátis** e cadastre-se com
um e-mail e uma senha que tenha pelo menos 10 caracteres, maiúscula, minúscula
e número. O Vite encaminha `/api` para `http://localhost:5000`.

O frontend inclui painel, cadastro/edição/exclusão de clientes, agenda,
confirmação de horários, perfil, alteração de senha, exportação JSON do perfil
do titular, negócio, clientes, compromissos e eventos de auditoria do titular,
além de exclusão de dados/conta com confirmação e contraste escuro. O arquivo
de exportação não inclui senhas, hashes ou tokens. Para testar os endpoints
de perfil diretamente no VS Code, use
[`api/Mso.Api/AccountProfile.http`](api/Mso.Api/AccountProfile.http).

## 4. Serviço opcional de IA

O chat requer uma conta Plus ou Professional e uma chave da Anthropic. Em
produção, o serviço de IA precisa da mesma chave JWT da API e da origem HTTPS
do frontend em `CORS_ORIGIN`.

Copie `ai-service\.env.example` para `ai-service\.env`, configure `JWT_KEY` com
o mesmo valor definido em `Jwt:Key` e preencha `ANTHROPIC_API_KEY`. Depois, em
outro terminal:

```powershell
Set-Location ai-service
npm ci
npm run dev
```

O serviço carrega as variáveis do arquivo `.env` e fica disponível em
`http://localhost:4000`.

## Observações

- O acesso é feito com e-mail e senha cadastrados; não há uma conta padrão
  `admin`.
- O PostgreSQL do Compose é somente para desenvolvimento local. Para produção,
  use uma instância gerenciada, credenciais em um gestor de segredos e aplique
  migrações como etapa controlada de implantação.
- Foto de perfil ainda não está disponível.
- Verificação de e-mail e recuperação de senha exigem Resend configurado com
  chave, remetente verificado e URL pública.
- MFA TOTP está disponível; o segredo fica armazenado no PostgreSQL e ainda
  precisa de criptografia de aplicação antes de uma liberação pública.
- A cobrança usa assinaturas recorrentes do Mercado Pago. O plano só é ativado
  após a notificação de cobrança aprovada. O cancelamento fica em **Minha
  conta > Assinatura e pagamentos** e solicita o cancelamento ao Mercado Pago.
- Os preços mensais são R$ 99 (Plus) e R$ 150 (Professional); os anuais são
  R$ 99 e R$ 150, conforme definido para o MSO.

## Homologação no Render

O arquivo `render.yaml` prepara serviços separados para frontend, API, serviço
de IA e PostgreSQL de **homologação**. Os Dockerfiles e a configuração não
publicam o projeto por conta própria: conecte um repositório Git ao Render,
revise o Blueprint e confirme os recursos antes de provisionar.

O Blueprint usa recursos gratuitos apenas para testes. O PostgreSQL gratuito
do Render é temporário (expira após 30 dias), e serviços web gratuitos podem
hibernar; use somente dados sintéticos e credenciais sandbox. Não use essa
configuração como ambiente de produção ou para pagamentos reais.

Ao configurar o Blueprint, os endereços públicos do frontend e da API são
configurados manualmente para evitar referências circulares entre serviços.
Use as URLs HTTPS que o Render atribuir a cada serviço e preencha no painel,
sem enviar secrets pelo chat:

- `MercadoPago__AccessToken`: credencial de teste do vendedor de teste.
- `MercadoPago__WebhookSecret`: segredo de assinatura de webhook do aplicativo.
- `MercadoPago__WebhookUrl`: URL HTTPS do serviço API terminada em
  `/api/billing/webhook`.
- `Cors__Origins__0` e `CORS_ORIGIN`: origem HTTPS do frontend.
- `App__PublicUrl`: origem HTTPS do frontend.
- `MSO_API_URL` e `VITE_API_URL`: origem HTTPS da API.
- `VITE_AI_API_URL`: origem HTTPS do serviço de IA.
- `ANTHROPIC_API_KEY`: chave do provedor de IA, se quiser testar o chat.
- `Resend__ApiKey` e `Resend__FromEmail`: chave e remetente verificado para
  confirmação de e-mail e recuperação de senha.

`Jwt__Key` é gerada pelo Render e compartilhada somente com o serviço de IA.
`DATABASE_URL` vem do banco gerenciado. As variáveis `VITE_API_URL` e
`VITE_AI_API_URL` contêm apenas endereços públicos, nunca tokens ou senhas.
Configure no Mercado Pago os eventos `subscription_preapproval` e
`subscription_authorized_payment`; as notificações são verificadas por
assinatura e consultadas novamente na API do provedor antes de alterar o plano.

Para homologação, `Database__RunMigrationsOnStartup=true` aplica as migrations
na inicialização da API. Em produção, use migração controlada antes do deploy,
configure backup/restauração e não habilite migração concorrente por instâncias
da aplicação.
"# mso" 
"# mso" 
"# mso" 
"# mso" 
