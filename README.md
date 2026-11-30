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

**Tudo começa pelo CPF.** Todo mundo que entra no prédio fica no cadastro (nome, CPF, foto e
passagens). Na portaria e no pré-cadastro, a primeira coisa é digitar o CPF:

- **Já cadastrado** → aparecem nome e foto para conferir o rosto; a foto do cadastro é enviada de
  novo à leitora (ou tira-se outra, se o rosto mudou). Nada de cadastro duplicado.
- **CPF sem cadastro** → pede nome (e celular, no pré-cadastro) e a foto.

Portaria e consultórios só fazem **busca exata por CPF** (limitada a `Portal:CpfLookupsPerMinute`
por minuto e registrada no log). A lista de pessoas, o histórico de passagens, editar e apagar
cadastro ficam só na **Administração → Pessoas**.

**Visitante na portaria**
1. A portaria escolhe o consultório → **+ Visitante** → CPF → (cadastro) → foto.
2. O consultório recebe o cartão com foto e os botões **Liberar entrada / Recusar**, com três
   bipes, aviso na tela, contador e push (mesmo com o app fechado).
3. Ao liberar: a Ponte cadastra a face nas leitoras conforme a regra do consultório, válida por
   `Portal:WalkInValidityHours` (padrão 4 h). A portaria recebe **"pode subir"**; os dois veem
   **"entrou às 14:32"** e **"saiu às 15:10"**.
4. Sem resposta em `Portal:PendingTimeoutMinutes` (padrão 20 min), o pedido expira.

**Pré-cadastro (não passa pela portaria)**
1. O consultório digita o CPF, dia e horário. Quem já tem foto entra com ela; quem não tem
   recebe um **link** para tirar a selfie (botão de WhatsApp pronto), ou a foto é tirada na hora.
2. O link é de uso único, pede consentimento e vence com o pré-cadastro.
3. A Ponte guarda e só envia às leitoras `Bridge:LeadTimeMinutes` (padrão 60 min) antes do início
   — o 8190H tem data de *vencimento*, não de início, então quem segura o "a partir de" é a Ponte.
4. Cancelar antes da hora só descarta; depois de cadastrado, remove das leitoras.

## Regras de entrada e saída (por consultório)

O térreo tem leitoras de **entrada** e de **saída** (cadastradas em Administração → Catracas).
Cada consultório tem uma regra, escolhida no cadastro dele:

| Regra | Entrada | Depois de entrar | Saída |
| --- | --- | --- | --- |
| **1. Uma entrada e uma saída** | face nas leitoras de entrada e de saída | sai das leitoras de entrada (não entra de novo) | ao passar na saída, a face é removida de todas |
| **2. Saída com liberação** | face só nas leitoras de entrada | fica sem leitora nenhuma | o consultório clica **Liberar saída** → face vai para as de saída; ao passar, é removida |

A Ponte acompanha as passagens a cada `Bridge:EntriesPollSeconds` (padrão 5 s) e troca as
leitoras no AcessoFacial. Quem já entrou não pode ter o acesso cancelado (prenderia na catraca);
na regra 2, o consultório vê no topo do chat quem está no prédio aguardando a liberação.

## Catracas

Administração → Catracas: cadastrar, editar, testar e excluir leitoras (o cadastro técnico — IP,
número de série, senha — é feito no AcessoFacial pela Ponte, na hora) e definir o **sentido**
(entrada/saída). Leitoras que já existiam no AcessoFacial aparecem para vincular. Com a Ponte
desconectada, a tela avisa e só permite mudar o sentido.

## Notificações

- **Dentro do app**: aviso com quem mandou e o texto, em qualquer tela, que abre a conversa ao
  tocar (não aparece para a conversa que já está aberta); som; conversa piscando na lista.
- **Contadores**: não lidas + visitantes aguardando no menu, na aba do navegador ("(3) Portaria")
  e no ícone do app instalado.
- **Push** (app fechado/minimizado): enviado com prioridade alta para pedidos de liberação. No
  menu do usuário: **Ativar alertas neste aparelho** e **Testar notificação** (mostra o que deu
  errado, se der). No iPhone, só funciona com o app instalado na Tela de Início e com
  `Push:Subject` sendo um e-mail real (a Apple recusa `localhost`).

Cada consultório só vê o próprio chat, os próprios pedidos e os próprios pré-cadastros
(conferido no servidor, com teste). Quem libera é o consultório; a portaria pede e cancela.

## LGPD (foto = dado biométrico)

- O cadastro guarda a foto para as próximas visitas. A portaria declara que informou a pessoa; na
  selfie, a própria pessoa consente. A data do consentimento fica no cadastro.
- **Eliminação**: Administração → Pessoas → **Apagar cadastro** remove nome, CPF e foto (o
  histórico dos consultórios fica sem identificação). Também dá para apagar só a foto.
- **Retenção automática** (opcional): `Portal:PeopleRetentionMonths` apaga quem não volta há N meses
  (0 = guardar até apagar manualmente). Defina com o jurídico/DPO do prédio.
- CPF aparece mascarado nos pedidos (***.456.789-**); inteiro só na Administração.
- Na Ponte, a cópia local da foto é apagada após o cadastro. No AcessoFacial, a face sai da leitora
  na saída e o visitante é revogado ao vencer (`VisitorExpirationJob`).
- O Portal confere a foto pelo conteúdo (JPEG/PNG/WebP), não pela extensão.

## Mudança necessária no AcessoFacial

O AcessoFacial hoje só tem visitante **sem face** (QR, 1 quarto) e usuário permanente **com face
sem validade**. O patch `docs/acessofacial-portaria.patch` acrescenta:

- `api/portaria/visitors` (criar com foto + validade + leitoras, status, passagens, trocar leitoras,
  revogar) — rota própria, sem mexer nas telas existentes;
- `UserSyncService`: visitante **com foto** é cadastrado com face (o resto continua igual).

Os 427 testes unitários do AcessoFacial passam com o patch. Aplicar:

```bash
cd AcessoFacial
git checkout -b portaria-visitante-face
git am ../Portaria/docs/acessofacial-portaria.patch
```

Crie no AcessoFacial um usuário de sistema para a Ponte com perfil **Operator** (cadastra
visitantes e também gerencia as leitoras pela tela de Catracas do Portal).

## Rodando em desenvolvimento

Requisitos: .NET 10 SDK, Node 20+, Python 3 (só para o AcessoFacial falso).

```bash
# 1. front-end (gera src/Portaria.Portal/wwwroot)
cd web && npm install && npm run build && cd ..

# 2. AcessoFacial falso (já vem com uma leitora de entrada e uma de saída; cadastro pronto
#    em 3 s, "entra" 10 s depois e "sai" 10 s depois de ter a face na leitora de saída)
python3 tools/fake_acessofacial.py 5005

# 3. Portal — SQLite local, admin/admin12345 (appsettings.Development.json)
dotnet run --project src/Portaria.Portal          # http://localhost:5080

# 4. Ponte
cd src/Portaria.Bridge
DOTNET_ENVIRONMENT=Development \
AcessoFacial__BaseUrl=http://localhost:5005 AcessoFacial__Username=ponte AcessoFacial__Password=x \
dotnet run
```

Depois, em Administração → Catracas, use **Usar nesta portaria** nas duas leitoras do AcessoFacial
falso (uma como Entrada, outra como Saída).

Para mexer no front com recarga automática: `cd web && npm run dev` (http://localhost:5173, com
proxy para o Portal). Nome com "sem rosto" no AcessoFacial falso simula a recusa do aparelho.

Testes: `dotnet test` (29 testes: fluxo completo Portal ↔ Ponte, regras 1 e 2, CPF, catracas, permissões).

## Produção

### Portal (VPS)

Hospedagem compartilhada (Hostinger/cPanel) **não serve**: precisa rodar .NET e manter WebSocket.
Uma VPS Linux pequena com PostgreSQL resolve. HTTPS é obrigatório (câmera, push e PWA exigem).

```bash
cd web && npm ci && npm run build && cd ..
dotnet publish src/Portaria.Portal -c Release -o /opt/portaria/portal
```

Variáveis de ambiente (nunca versionar segredos; `Push__Subject` precisa ser um e-mail real, porque o push do iPhone recusa `localhost`):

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
As leitoras não são configuradas aqui: depois que a Ponte conectar, cadastre ou vincule as
catracas em Administração → Catracas no Portal, marcando cada uma como Entrada ou Saída.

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
