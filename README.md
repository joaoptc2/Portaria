# Portaria — gestão de pessoas do prédio

Chat entre a **portaria** e os **consultórios**, liberação de visitantes com um toque e
**pré-cadastro** para a pessoa entrar direto pela catraca facial. Integra com o
[AcessoFacial](https://github.com/joaoptc2/AcessoFacial), que continua sendo quem fala com os
controladores 8190H.

| Consultório recebe o pedido | Portaria vê a liberação |
|---|---|
| ![](docs/04-consultorio-pedido.png) | ![](docs/06-portaria-liberado.png) |

| Selfie do pré-cadastro (celular do visitante) | Consultório no celular |
|---|---|
| ![](docs/10-selfie-celular.png) | ![](docs/14-consultorio-celular.png) |

## Arquitetura

Os consultórios não acessam a rede do servidor facial. Por isso o sistema tem **duas partes**:

```
 Consultórios / Portaria (navegador ou app instalado — PWA)
                │ internet (HTTPS + WebSocket)
                ▼
 ┌───────────────────────────────────────────────┐
 │ PORTAL (nuvem/VPS) — src/Portaria.Portal      │
 │ .NET 10 · SignalR · PostgreSQL · Web Push     │
 │ chat, pedidos, pré-cadastros, usuários        │
 └───────────────────────▲───────────────────────┘
                         │ conexão que SAI do prédio (SignalR)
                         │ nenhuma porta aberta na rede local
 ┌───────────────────────┴───────────────────────┐
 │ PONTE (servidor do prédio) — src/Portaria.Bridge
 │ fila local SQLite · cadastra a face pela API   │
 │ do AcessoFacial · avisa "entrou na catraca"    │
 └───────────────────────┬───────────────────────┘
                         ▼ rede local
              AcessoFacial → catracas 8190H
```

- **A nuvem nunca fala com as catracas.** Ela manda *comandos* ("cadastrar Fulano, com esta foto,
  válido até 18h") e a Ponte executa contra o AcessoFacial.
- **Sem internet, as catracas continuam funcionando.** Quem as comanda é o servidor local. A Ponte
  guarda os comandos (com a foto) e executa no horário certo; relatórios pendentes são entregues
  quando a conexão volta. O Portal reenvia o que a Ponte não confirmou.
- **Tudo é idempotente**: comandos e relatórios têm Id e podem chegar repetidos.

| Pasta | O quê |
|---|---|
| `src/Portaria.Shared` | Contrato Portal ↔ Ponte (comandos e relatórios) |
| `src/Portaria.Portal` | API, hubs SignalR, regras, push, serve o PWA (`wwwroot/`) |
| `src/Portaria.Bridge` | Serviço do prédio (Windows Service ou systemd) |
| `web/` | PWA em React + TypeScript (Vite). O build vai para o `wwwroot` do Portal |
| `tests/Portaria.Tests` | Testes de ponta a ponta (Portal em memória + Ponte real + AcessoFacial falso) |
| `tools/fake_acessofacial.py` | AcessoFacial falso para demonstrar sem catraca |
| `docs/acessofacial-portaria.patch` | Mudança necessária no AcessoFacial (ver abaixo) |

## Fluxos

**Visitante na portaria**
1. A portaria escolhe o consultório → **+ Visitante** → foto (webcam ou arquivo) + nome.
2. O consultório recebe o cartão com foto e os botões **Liberar entrada / Recusar**, com três
   bipes, título piscando e push (mesmo com o app fechado).
3. Ao liberar: a Ponte cadastra a face nas catracas, válida por `Portal:WalkInValidityHours`
   (padrão 4 h). A portaria recebe **"pode subir"** e, quando a pessoa passa, os dois veem
   **"entrou às 14:32"**.
4. Sem resposta em `Portal:PendingTimeoutMinutes` (padrão 20 min), o pedido expira.

**Pré-cadastro (não passa pela portaria)**
1. O consultório informa nome, dia e horário e escolhe: **tirar/anexar a foto agora** ou
   **enviar um link** para o visitante tirar a selfie (botão de WhatsApp pronto).
2. O link é de uso único, pede consentimento e vence com o pré-cadastro.
3. A Ponte guarda e só envia às catracas `Bridge:LeadTimeMinutes` (padrão 60 min) antes do início
   — o 8190H tem data de *vencimento*, não de início, então quem segura o "a partir de" é a Ponte.
4. Cancelar antes da hora só descarta; depois de cadastrado, remove das catracas.

Cada consultório só vê o próprio chat, os próprios pedidos e os próprios pré-cadastros
(conferido no servidor, com teste). Quem libera é o consultório; a portaria pede e cancela.

## LGPD (foto = dado biométrico)

- Portaria declara que informou o visitante; na selfie, o próprio visitante consente.
- A foto **sai do Portal** assim que a Ponte confirma o cadastro, ou na hora em caso de recusa,
  cancelamento ou expiração; teto de `Portal:PhotoMaxRetentionHours` após o fim da validade.
- A Ponte apaga a cópia local após o cadastro. No AcessoFacial, o visitante é revogado e removido
  da catraca ao vencer (`VisitorExpirationJob`).
- O Portal confere a foto pelo conteúdo (JPEG/PNG/WebP), não pela extensão.

## Mudança necessária no AcessoFacial

O AcessoFacial hoje só tem visitante **sem face** (QR, 1 quarto) e usuário permanente **com face
sem validade**. O patch `docs/acessofacial-portaria.patch` acrescenta:

- `api/portaria/visitors` (criar com foto + validade + catracas, status, passagens, revogar) —
  rota própria, sem mexer nas telas existentes;
- `UserSyncService`: visitante **com foto** é cadastrado com face (o resto continua igual).

Os 427 testes unitários do AcessoFacial passam com o patch. Aplicar:

```bash
cd AcessoFacial
git checkout -b portaria-visitante-face
git am ../Portaria/docs/acessofacial-portaria.patch
```

Crie no AcessoFacial um usuário de sistema para a Ponte (perfil **Reception** basta).

## Rodando em desenvolvimento

Requisitos: .NET 10 SDK, Node 20+, Python 3 (só para o AcessoFacial falso).

```bash
# 1. front-end (gera src/Portaria.Portal/wwwroot)
cd web && npm install && npm run build && cd ..

# 2. AcessoFacial falso (cadastro fica pronto em 3 s; "entra" na catraca em 12 s)
python3 tools/fake_acessofacial.py 5005

# 3. Portal — SQLite local, admin/admin12345 (appsettings.Development.json)
dotnet run --project src/Portaria.Portal          # http://localhost:5080

# 4. Ponte
cd src/Portaria.Bridge
DOTNET_ENVIRONMENT=Development \
AcessoFacial__BaseUrl=http://localhost:5005 AcessoFacial__Username=ponte AcessoFacial__Password=x \
AcessoFacial__TurnstileControllerIds__0=11111111-1111-1111-1111-111111111111 \
dotnet run
```

Para mexer no front com recarga automática: `cd web && npm run dev` (http://localhost:5173, com
proxy para o Portal). Nome com "sem rosto" no AcessoFacial falso simula a recusa do aparelho.

Testes: `dotnet test` (17 testes, incluindo o fluxo completo Portal ↔ Ponte).

## Produção

### Portal (VPS)

Hospedagem compartilhada (Hostinger/cPanel) **não serve**: precisa rodar .NET e manter WebSocket.
Uma VPS Linux pequena com PostgreSQL resolve. HTTPS é obrigatório (câmera, push e PWA exigem).

```bash
cd web && npm ci && npm run build && cd ..
dotnet publish src/Portaria.Portal -c Release -o /opt/portaria/portal
```

Variáveis de ambiente (nunca versionar segredos):

```
ASPNETCORE_URLS=http://127.0.0.1:5080
Database__Provider=Postgres
ConnectionStrings__Default=Host=localhost;Database=portaria;Username=portaria;Password=...
Jwt__Key=<48+ caracteres aleatórios>
Bridge__ApiKey=<chave longa aleatória, a mesma da Ponte>
Seed__AdminUsername=admin
Seed__AdminPassword=<senha inicial — troque no primeiro acesso>
Portal__BuildingName=Edifício Central Médico
Push__Subject=mailto:ti@seupredio.com.br
```

As migrações do PostgreSQL rodam sozinhas na partida. Proxy reverso (nginx ou Caddy) na frente,
com suporte a WebSocket em `/hubs/`. Exemplo nginx:

```nginx
location / {
    proxy_pass http://127.0.0.1:5080;
    proxy_http_version 1.1;
    proxy_set_header Upgrade $http_upgrade;
    proxy_set_header Connection $connection_upgrade;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    client_max_body_size 10m;
}
```

### Ponte (servidor do prédio, ao lado do AcessoFacial)

```bash
dotnet publish src/Portaria.Bridge -c Release -o C:\Portaria\Bridge     # ou /opt/portaria/bridge
```

Edite o `appsettings.json` publicado (`Bridge:PortalUrl`, `Bridge:ApiKey`, `AcessoFacial:*`).
Os Ids das catracas estão na tela de Controladores do AcessoFacial; na partida a Ponte confere
e registra no log o nome de cada catraca configurada.

- Windows: `sc create "Portaria Bridge" binPath= "C:\Portaria\Bridge\Portaria.Bridge.exe" start= auto`
- Linux: unit do systemd com `Type=notify` e `ExecStart=/opt/portaria/bridge/Portaria.Bridge`

Só precisa de **saída** HTTPS para o Portal. Nenhuma porta é aberta no roteador do prédio.

### Instalar o app nos consultórios

Abra o endereço do Portal no Chrome/Edge → ícone de instalar na barra de endereço → **Ativar
alertas**. No iPhone: Safari → Compartilhar → *Adicionar à Tela de Início* (push no iOS só
funciona com o app instalado).

## Próximos passos sugeridos

- Aviso de "pessoa entrou" vem por consulta a cada 20 s; dá para trocar por evento empurrado pelo
  AcessoFacial.
- Pré-cadastro recorrente (paciente de toda terça).
- Relatório de visitas por consultório (o histórico já está no banco).
- Validar com um 8190H real o cadastro de visitante com face e validade (`Person.Expiry`).
