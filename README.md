# Controller Mapper

Remapeador universal de controle pra Windows. Fica rodando em segundo plano, percebe qual
jogo você abriu e troca o mapeamento sozinho. Pro jogo, o que aparece é um controle Xbox
comum (ou teclado e mouse); ele nem fica sabendo que teve tradução no caminho.

---

## Demonstração

As telas do app. A interface é uma janela WebView2 sem moldura (internamente ela se chama
Glyph).

**Perfis** — sua biblioteca de mapeamentos, com o que está ativo agora em destaque.

![Tela de perfis](assets/screenshots/perfis.png)

**Editor visual** — clique num botão ou stick no mapa do controle e diga o que ele faz (controle, tecla ou mouse).

![Editor visual de mapeamento](assets/screenshots/editor.png)

**Troca por jogo** — declare qual perfil entra sozinho quando cada jogo abre.

![Troca automática de perfil por jogo](assets/screenshots/jogos.png)

**Onboarding** — detecta o controle assim que ele conecta.

![Detecção do controle no onboarding](assets/screenshots/onboarding.png)

## O que ele faz

- Remapeia botão, stick e gatilho por perfil: troca de botão, inverte eixo, mexe em deadzone
  e sensibilidade.
- O controle físico pode virar um Xbox 360 virtual (pra jogo que fala gamepad) ou sair como
  teclado e mouse via `SendInput` (pra jogo de mouse+teclado).
- Troca de perfil sozinho. Ele observa os processos abertos e ativa o perfil que você marcou
  pra cada jogo; quando o jogo fecha, volta pro perfil anterior (pilha LIFO).
- Esconde o controle físico dos outros apps com o HidHide, então não chega input dobrado —
  só o próprio app continua lendo ele.
- Mora na bandeja. Fechar a janela só esconde, o remap continua ativo; quem encerra de vez é
  o "Sair". Roda uma instância só.
- Editor visual: um mapa do controle onde você clica no botão ou stick pra configurar, com o
  input físico acendendo ao vivo. Os perfis ficam salvos em disco.

## Como funciona

```
Controle físico ──► leitura (HID / XInput) ──► RemapEngine (perfil) ──┬─► Xbox 360 virtual (ViGEmBus)
        │                                                             └─► teclado/mouse (SendInput)
        └─ oculto dos outros apps via HidHide
```

- `ControllerMapper.Core` é a engine de remapeamento (perfis, deadzones, transforms, troca
  automática). Não depende de driver nem de UI, dá pra testar headless.
- `ControllerMapper.Drivers` é a parte Win32/driver, escondida atrás de interfaces: leitura
  HID, ViGEmBus (controle virtual), HidHide (esconde o físico), SendInput e o watcher de
  processos por WMI.
- `ControllerMapper.App` é a casca: tray mais a janela WebView2 sem moldura que serve a UI
  HTML/CSS de [`assets/ui-proto/`](./assets/ui-proto/). UI e engine conversam no mesmo
  processo, sem IPC.

## Controles suportados

- DualShock 4 (DS4) por HID, em USB ou Bluetooth. L2/R2 vêm analógicos e independentes.
- 8BitDo, tanto em DInput (HID) quanto em XInput.
- Xbox e compatíveis, por XInput.

Uma ressalva sobre o HidHide: ele esconde só a metade HID do controle. Jogo que usa a API
XInput continua enxergando controles XInput mesmo escondidos. Se você quer um caminho 100%
limpo, deixe o controle em modo DInput.

## Pré-requisitos

- Windows 10/11 (x64)
- .NET 8 SDK
- ViGEmBus, o driver do controle virtual ([nefarius/ViGEmBus](https://github.com/nefarius/ViGEmBus))
- HidHide, pra esconder o controle físico ([nefarius/HidHide](https://github.com/nefarius/HidHide))

Pra instalar tudo de uma vez, abra o PowerShell como Administrador na raiz do projeto e rode:

```powershell
powershell -ExecutionPolicy Bypass -File .\setup.ps1
```

O script confere e instala `.NET 8 SDK`, `ViGEmBus` e `HidHide` via `winget`.

Se algum driver de kernel foi instalado agora, reinicie o Windows. Eles costumam só ficar
100% depois de um reboot.

## Rodando o app

```powershell
dotnet run --project src/ControllerMapper.App -c Release
```

O app sobe na bandeja. Conecte o controle, escolha um perfil e clique em Ativar. O editor é
onde você cria e ajusta perfis e define quais executáveis disparam a troca automática.

Os testes da engine não precisam de driver nem de controle físico:

```powershell
dotnet test src/ControllerMapper.Tests
```

## Gerar um .exe (uso próprio)

Pra não ficar rodando `dotnet run` toda vez, dá pra publicar um executável. Não precisa
assinar nada: assinatura só serve pra distribuir pros outros sem o aviso do SmartScreen, e um
build que você mesmo gera roda direto.

```powershell
dotnet publish src/ControllerMapper.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

O resultado sai em `src/ControllerMapper.App/bin/Release/net8.0-windows/win-x64/publish/`. Daí
é só criar um atalho do `ControllerMapper.App.exe`.

Alguns detalhes:

- `--self-contained true` leva o runtime do .NET junto, então roda até em máquina sem .NET
  instalado (o pacote fica em ~150 MB). Se você já tem o .NET 8 Desktop Runtime, use
  `--self-contained false` pra um pacote bem menor.
- As pastas `ui/` e `profiles/` ficam ao lado do `.exe` (é de lá que o app lê), então mantenha
  a pasta `publish/` inteira junto.
- Não ligue o `PublishTrimmed`: o WPF não é compatível com trimming e quebra em runtime.
- A máquina ainda precisa do WebView2 Runtime (já vem no Windows 11) e dos drivers ViGEmBus e
  HidHide (o `setup.ps1` resolve).

## Perfis

Cada perfil é um arquivo JSON: botões, transforms de eixo e a lista de `.exe` que disparam a
auto-troca. Os exemplos vão junto com o app, em
[`src/ControllerMapper.App/profiles/`](./src/ControllerMapper.App/profiles/):

- `default.json` — passthrough 1:1 (DS4 → Xbox).
- `swap-ab.json` — troca os botões de ação.
- `fps-wasd.json` — stick esquerdo vira WASD, stick direito vira mouse.
- `mira-suave.json` — sensibilidade e curva de mira ajustadas.

O que o perfil não lista cai no mapeamento padrão (fall-through), então perfil curto só
precisa descrever as diferenças.

## Estrutura do projeto

```
controller-mapper/
├─ ControllerMapper.sln       # solution .NET
├─ setup.ps1                  # instala pré-requisitos (rodar como Admin)
├─ src/                       # app de produção
│  ├─ ControllerMapper.Core/      # engine puro (perfis, remap, auto-troca)
│  ├─ ControllerMapper.Drivers/   # HID, ViGEmBus, HidHide, SendInput, WMI
│  ├─ ControllerMapper.App/       # tray + janela WebView2 frameless
│  └─ ControllerMapper.Tests/     # testes do Core (headless)
├─ assets/                    # UI (HTML/CSS) e identidade visual
└─ poc/                       # código de validação técnica (referência/sandbox)
```

## Notas de desenvolvimento

A pasta [`poc/`](./poc/) tem os experimentos que rodei antes de montar o app: leitura de
controle, controle virtual, ocultação do físico, passthrough, perfis, saída de teclado/mouse,
troca por jogo e latência. Ficou no repo como referência; o app em `src/` foi reescrito por
cima dela.

## Licença

[MIT](./LICENSE).
