# Controller Mapper

Aplicativo de desktop (Windows) para **remapeamento universal de controles**: roda em segundo plano,
detecta o jogo aberto e aplica automaticamente um perfil de mapeamento que o jogo enxerga como hardware real.

> **Fase atual: Prova de Conceito (POC).** O objetivo agora é só validar a viabilidade técnica.
> O plano completo de experimentos está em [`docs/POC_ROADMAP.md`](./docs/POC_ROADMAP.md).
> A visão de arquitetura do projeto **real** (pós-POC) está em [`docs/ARCHITECTURE.md`](./docs/ARCHITECTURE.md).

---

## Início rápido

### 1. Instalar os pré-requisitos de software

Abra o **PowerShell como Administrador** na raiz do projeto e rode:

```powershell
powershell -ExecutionPolicy Bypass -File .\setup.ps1
```

O script instala/verifica, via `winget`:

- **.NET 8 SDK** (`Microsoft.DotNet.SDK.8`)
- **ViGEmBus** (`ViGEm.ViGEmBus`) — driver do controle virtual
- **HidHide** (`Nefarius.HidHide`) — driver para ocultar o controle físico

> **Reinicie o Windows** depois, se algum driver foi instalado agora — drivers de kernel costumam só ficar 100% ativos após um reboot.

### 2. Rodar o Experimento 1 (leitura de controle)

Dois backends, porque os controles não falam a mesma língua:

```powershell
cd poc\ControllerMapper.Poc

# Backend HID/DInput  -> DS4 e 8BitDo em modo D (mostra o report bruto decodificado)
dotnet run

# Backend XInput      -> 8BitDo em modo X e Xbox (estado normalizado, LT/RT independentes, botões nomeados)
dotnet run -- xinput
```

No modo HID, liste os dispositivos, escolha o índice e mexa nos controles — cada mudança aparece em hex,
com o report do 8BitDo já decodificado. No modo XInput, o primeiro controle conectado é lido direto.

> O **DS4 é HID nativo** (use o backend HID). O **8BitDo em modo X** e controles Xbox usam o backend XInput.
> Para colocar o 8BitDo em modo X, normalmente segure **START + X** ao ligar.

---

## Estrutura do projeto

```
controller-mapper/
├─ ControllerMapper.sln     # solution (.NET) — referencia o projeto POC
├─ setup.ps1               # instala pré-requisitos (rode como Admin)
├─ README.md               # este arquivo
├─ .gitignore
├─ docs/
│  ├─ ARCHITECTURE.md       # arquitetura do projeto REAL (pós-POC)
│  └─ POC_ROADMAP.md        # roadmap da POC (experimentos + go/no-go)
├─ poc/                     # código de validação técnica (descartável)
│  └─ ControllerMapper.Poc/
│     ├─ ControllerMapper.Poc.csproj
│     ├─ Program.cs         # Exp. 1: leitura HID + XInput
│     └─ VirtualPad.cs      # Exp. 2: controle Xbox 360 virtual (ViGEmBus)
└─ src/                     # projeto REAL (reservado; ver src/README.md)
```

> **POC vs. REAL:** tudo em `poc/` é validação que pode ser descartada sem dó.
> O app de produção nasce em `src/` quando o go/no-go da POC fechar.

---

## Hardware e jogos de teste (já disponíveis)

- **Controles:** DualShock 4 (DS4) + 8BitDo
- **Jogo single-player (passthrough):** Hero Siege
- **Jogo com anti-cheat (Exp. 9):** Teamfight Tactics (TFT)

### Observações importantes

**8BitDo — modo de operação.** O 8BitDo aparece de formas diferentes no HID conforme o modo em que liga
(DInput, XInput, Switch, etc.). Para os testes, escolha um modo e seja consistente. Combinações comuns ao ligar:
`START + B` para DInput/genérico, `START + X` para XInput. Confira o manual do seu modelo. O **DS4 via cabo USB**
já aparece direto como HID.

**TFT usa Riot Vanguard.** O TFT roda sobre o cliente da Riot, que exige o **Vanguard** — um anti-cheat de
**modo kernel que carrega no boot** e é bastante rigoroso com outros drivers de kernel e com input virtual.
Por isso o Experimento 9 com TFT é um teste *duro* (e realista): a pergunta principal não é só "o mapeamento
funciona", mas "o Vanguard tolera o ViGEmBus/HidHide presentes no sistema". Como o TFT é jogado essencialmente
com **mouse/teclado**, o mapeamento relevante ali é controle → teclado/mouse (Experimento 6), não o gamepad virtual.
**Use uma conta descartável** e não se surpreenda se houver bloqueio — isso confirmaria a limitação já prevista na arquitetura.

---

## Stack

C# / .NET 8 (`net8.0-windows`). Pacotes: `HidSharp` (leitura HID) e `Nefarius.ViGEm.Client` (controle virtual).
Se o `dotnet restore` reclamar de alguma versão fixada, rode `dotnet add package <nome>` para puxar a mais recente.

> A camada de saída de gamepad deve ficar atrás de uma interface, porque o ViGEmBus está arquivado e pode,
> no futuro, ser trocado por outro backend sem reescrever o resto.
