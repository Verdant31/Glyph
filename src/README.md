# src/ — Aplicativo

Esta pasta é o **aplicativo de produção** do Controller Mapper, escrito em C# / .NET 8 com a
UI HTML/CSS hospedada via WebView2, em processo único (tray). A decisão de stack e as
alternativas rejeitadas estão em
[`../docs/adr/0001-stack-de-implementacao.md`](../docs/adr/0001-stack-de-implementacao.md).

## Estrutura de projetos

```
src/
├─ ControllerMapper.Core/      # engine puro: perfis, remap, deadzones, layers, macros
│                              # SEM UI, SEM dependência de driver — testável headless
├─ ControllerMapper.Drivers/   # o que é Win32/driver-bound, atrás de interfaces:
│                              #   IVirtualPad (ViGEmBus hoje), HidHide, SendInput, leitura HID
├─ ControllerMapper.App/       # casca do app: tray + janela WebView2 frameless
│                              # serve a UI de assets/ui-proto/ e orquestra Core + Drivers
└─ ControllerMapper.Tests/     # testes do Core sem precisar de driver/controle físico
```

### Por que essa divisão

- **`Core` não conhece Windows.** Toda a lógica de mapeamento (o maior valor do produto) fica
  isolada de drivers e da UI, então dá pra testar o engine de forma headless e rápida.
- **`Drivers` isola o risco do ViGEmBus.** A saída de gamepad mora atrás da interface `IVirtualPad`;
  o ViGEmBus está arquivado e pode ser trocado por outro backend sem tocar no `Core`
  (ver [`../docs/ARCHITECTURE.md` §7.1](../docs/ARCHITECTURE.md#L164)).
- **`App` é só a casca.** Tray + engine + janela WebView2 vivem no **mesmo processo**; UI e engine
  conversam in-process (`PostWebMessage` / `WebMessageReceived`), sem IPC. A janela é *frameless* e
  reusa o protótipo HTML/CSS de [`../assets/ui-proto/`](../assets/ui-proto/) — inclusive a titlebar custom.

## Sobre a `poc/`

Tudo em [`../poc/`](../poc/) é validação técnica que precede este app e permanece apenas como
referência histórica. O produto **não herdou atalhos** tomados durante a validação: o código foi
reescrito sobre a estrutura acima.

Visão de arquitetura completa: [`../docs/ARCHITECTURE.md`](../docs/ARCHITECTURE.md).
Decisão de stack e alternativas rejeitadas: [`../docs/adr/0001-stack-de-implementacao.md`](../docs/adr/0001-stack-de-implementacao.md).
