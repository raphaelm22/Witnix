---
title: O app percebe quando o Host cai, avisa e se reconecta
status: review
plan: docs/specs/plan.md#33
baseline: 0d96ceb
---

## Intent
Se o Host cair, o app não percebe. A tela continua mostrando "gravando", com o cronômetro andando, enquanto nada é gravado.
O usuário só descobre ao clicar em algo. O contrário já é tratado: se o app cai, o Host o relança.

## Evidência (só leitura do código; não reproduzido)
- `src/Witnix.App` não usa `Disconnected`, `Completion` nem `ConnectionLostException` em nenhum lugar.
- O cronômetro é calculado no app a partir do último estado recebido (`MainViewModel.ShowElapsed`).
- `ConnectAsync` roda uma vez só (`connecting ??= ConnectOnceAsync()`).
- Muitos manipuladores são `async void` sem `try`. Com a conexão caída, a exceção vai para a thread da UI, e `AppLog.Hook` só a
  registra ("the app still closes as before"). É provável que o próximo clique feche o app: confirmar.
- `RecordingViewModel.SaveNotesAsync` marca as notas como salvas antes de o Host responder. Se a chamada falhar, o texto não é
  salvo de novo.

## Code map
- `src/Witnix.App/HostConnection.cs` (conexão; sem evento de queda)
- `src/Witnix.App/Views/MainWindow.axaml.cs:414-450` (`ConnectOnceAsync`), `:607-628` (`QuitAsync`), `:570-589`
- `src/Witnix.App/ViewModels/MainViewModel.cs:578-630` (`Apply`), `:821-831` (`ShowElapsed`)
- `src/Witnix.App/ViewModels/RecordingViewModel.cs:806-815` (`SaveNotesAsync`)
- `src/Witnix.Mcp/HostConnection.cs:46-72` (modelo: reconecta quando `rpc.IsDisposed`)

## Approach
1. `HostConnection` passa a entregar um `IHostApi` estável, que repassa as chamadas para a conexão atual e religa os eventos a
   cada reconexão. Os view models não mudam de instância, então edições em curso não se perdem.
2. Na queda: o estado de gravação é limpo na hora, aparece um aviso, e o app inicia o Host e reconecta. Limite de 3 tentativas em
   10 min, como no Host. Depois disso, o aviso mostra o botão "Tentar de novo".
3. Ao reconectar: Hello, estado atual e lista. Se havia gravação, o aviso diz que ela foi interrompida e que o trecho gravado
   está sendo recuperado (item 28).
4. Chamadas feitas durante a queda falham com uma mensagem, sem fechar o app.
5. As notas só contam como salvas depois da resposta do Host. Conferir o motivo da ordem atual: o aviso de mudança do próprio
   salvamento não pode recarregar o texto por cima do que o usuário está digitando.

## Boundaries
- Sair e atualizar o app não disparam reconexão.
- A gravação não recomeça sozinha.
- Compatível com NativeAOT: sem proxy gerado em tempo de execução.
- Textos nos dois idiomas.

## Edge cases
| Caso | Esperado |
|---|---|
| Host cai sem gravação | aviso curto, reconecta, a lista continua onde estava |
| Host cai gravando | "gravando" some em até 2 s; ao voltar, a gravação aparece como recuperada |
| Host cai com notas ou uma correção em edição | o texto fica na tela e é salvo depois |
| Host não abre mais | após o limite, aviso com "Tentar de novo"; o app continua aberto |
| O Host novo é de outra versão | mensagem de versão, sem laço de tentativas |
| App na bandeja | reconecta sem abrir a janela; a bandeja deixa de mostrar "gravando" |
| Barra flutuante ou diálogo aberto | não ficam mostrando uma gravação que não existe |

## Acceptance
- Encerrar o processo do Host durante uma gravação muda a tela em até 2 s, e o app volta a funcionar sem ser reaberto.
- Nenhuma ação do usuário durante a queda fecha o app.
- Notas digitadas durante a queda são salvas após a reconexão.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- `pwsh build/pack.ps1 -Step publish` sem aviso novo de trimming.
- À mão, em perfil isolado: encerrar o `Witnix.Host` com e sem gravação, com notas em edição e com o app na bandeja.

## Implementation notes
- `HostLink` é o `IHostApi` estável (um repasse de uma linha por método); `HostSupervisor` controla a queda e as 3 tentativas
  em 10 min; `HostConnection` só faz uma conexão. Sem proxy em tempo de execução.
- O `Hello` tem limite de 30 s. Um `IOException` da conexão vale como Host indisponível.
- Só a gravação do estado atual do Host aparece como "gravando"; outra ainda aberta no `metadata.json` aparece como
  "interrompida".
- Na queda, o `HostLink` publica um estado "ocioso": tela, bandeja, barra flutuante e janelas de pergunta reagem como a um
  estado normal. O diálogo de descartar, o de sair e o aviso de gravação automática são fechados à parte.
- Cliques durante a queda: a chamada falha com `HostUnavailableException`, tratada uma vez no `Dispatcher` (o aviso já diz o
  motivo), em vez de um `try` em cada manipulador.
- Notas, correção de frase, nomes dos falantes e nome da gravação que não chegaram ao Host são reenviados na reconexão,
  também de gravações que deixaram de estar abertas.
  O que não der para salvar fica guardado e é tentado de novo 5 vezes.
- Uma correção só muda a tela (substituir, desfazer, refazer) ou conta como salva depois da resposta do Host.
- Desligamento do sistema: a supervisão para antes da pergunta de saída e volta se a saída for cancelada. Sair espera
  até 65 s por uma tentativa em andamento, para não deixar um Host para trás.
- Uma recusa do Host no `Hello` conta como outra versão: não há nova tentativa.
- Sair à mão com o Host fora e texto não salvo pergunta antes (não no desligamento do sistema, nem no Encerrar do macOS).
- Fora: tags feitas durante a queda (mostram a mensagem); substituir/desfazer/refazer durante a queda não mudam nada;
  aviso fora da janela para quem está só na bandeja; queda durante o carregamento inicial cai na tela de erro de partida.
- À mão, em perfil isolado: encerrar o `Witnix.Host` com e sem gravação, com notas em edição, com o app na bandeja e com o
  diálogo de descartar aberto; `pwsh build/pack.ps1 -Step publish` (avisos de trimming).
