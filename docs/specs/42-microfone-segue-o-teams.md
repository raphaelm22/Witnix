---
title: O microfone da gravação segue o do Teams
status: review
plan: docs/specs/plan.md#42
baseline: 6693bfd
---

## Intent
1. **O Teams fica sem microfone.** Com a gravação automática, às vezes o Teams entra mudo, e só volta depois de trocar de
   microfone e voltar. A proteção existente (`MeetingMicWait`: o Teams pega o microfone primeiro) deixa passar casos.
2. **Mudo no Teams, o Witnix grava.** Quem se silencia no Teams, ou pelo ícone de microfone ao lado do relógio do Windows (que
   silencia só a chamada, não o dispositivo), continua sendo gravado e transcrito. O usuário quer que não seja.

## Evidência
- **Tela "Pronto para entrar?" (reproduzido em teste):** com o Teams no microfone, sem janela de chamada e sem áudio de chamada,
  `CheckMeetingStartAsync` começa a gravar depois de 4 s. Ao entrar, o Teams reabre o microfone com o Witnix já nele.
- **Limite de 20 s (só leitura):** `MeetingMicWait` libera a gravação mesmo sem o Teams no microfone.
- **No meio da chamada (só leitura):** `AppAudioDevices.ForMeeting` cai no microfone padrão quando o Teams solta o dele, e o Witnix
  continua com o dispositivo aberto. O Teams volta em segundo lugar.
- **Mudo:** só o botão do próprio Witnix silencia a faixa (`TrackRecorder.Muted`). Nada lê o mudo do Teams.
- **Não confirmado:** que abrir primeiro é o que cala o Teams no caso do usuário. Os logs do computador dele não foram vistos.

## Approach
1. **Início.** Em reunião do Teams, a gravação automática só começa quando há chamada: janela com os controles de chamada, ou áudio
   de chamada aberto há 20 s sem janela reconhecida. Sem áudio de chamada e sem janela é a tela de entrada: espera, sem limite.
2. **O microfone é do Teams.** A gravação começa pelo som do sistema. O microfone só é aberto quando o Teams o mantém há 3 s
   seguidos, e no mesmo dispositivo. Quando o Teams o solta, o Witnix fecha o dele; a lacuna vira silêncio, com as faixas
   alinhadas. Nunca se abre o microfone padrão por falta do microfone do Teams.
3. **Mudo.** Com a chamada muda no Teams, a faixa do microfone recebe silêncio, com o dispositivo aberto. O estado vem do botão de
   microfone da janela da chamada (id `microphone-button`, a confirmar numa reunião real), lido a cada 250 ms sobre o elemento
   já encontrado: esperar 2 s cortaria o começo da fala.
4. **Quem manda é o usuário.** O botão de microfone do Witnix liga a gravação da voz mesmo com o Teams mudo ou sem microfone
   (reunião na sala, por exemplo), até o fim da gravação ou até o usuário desligar.
5. **Na tela.** A barra do microfone fica parada e o motivo aparece: mudo no Teams, ou o Teams sem microfone.

## Boundaries
- Vale para o Teams. Zoom, Webex e Slack ficam como estão.
- Gravação iniciada pelo botão abre o microfone escolhido na hora, como hoje; só a regra 3 vale para ela, com chamada aberta.
- Estado do mudo desconhecido (botão não encontrado, erro de leitura) grava como hoje: perder a voz é pior que gravar a mais.
- Só leitura: nada é clicado nem enviado ao Teams.
- `Ipc.ContractVersion` continua 23 (ainda não publicada).

## Edge cases
- Só assistir: a gravação tem só o som do sistema, sem aviso de microfone parado.
- Fone conectado no meio: o Witnix segue o Teams depois que o Teams já está no dispositivo novo.
- Pausa, suspensão, troca de reunião e parte continuada com o microfone fechado.
- Janela da chamada minimizada, visão compacta e compartilhamento de tela: o botão pode sumir; vale o último estado lido por 10 s,
  depois desconhecido.
- `MicMuteOnStart` ligado: o mudo do Witnix continua valendo.

## Acceptance
- Na tela de entrada nada é gravado, dure quanto durar.
- Sem o Teams no microfone, o Witnix não o abre; há teste para antes, durante e depois de o Teams soltá-lo.
- Mudo no Teams: a faixa tem silêncio e o nível é zero; ao voltar, a voz é gravada em até 0,5 s.
- O botão do Witnix liga e desliga a voz nos dois casos.
- As faixas continuam alinhadas (diferença abaixo de 0,1 s) depois de abrir e fechar o microfone três vezes.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- À mão, numa reunião real: entrar mudo, esperar 1 min e ligar o microfone; ficar 30 s na tela de entrada; silenciar pelo Teams, por
  Ctrl+Shift+M e pelo ícone do Windows; conferir que o Teams nunca perde o microfone.

## Implementation notes
- Regras puras em `Core/Meetings/MeetingMicrophone.cs`; o microfone que fecha e reabre é `Audio/SwitchedSource.cs` (48 kHz fixos,
  envolve a fonte da plataforma); `Host/MeetingMicrophone.cs` liga os dois. `MeetingMicWait` foi removido.
- A espera pela chamada vem depois do `MeetingStartWatcher`: no Teams a gravação começa assim que os controles aparecem.
- O botão do Witnix só passa por cima do Teams se, ao ser ligado, o Teams estiver retendo a voz (mudo ou sem microfone). Desligar e
  ligar com o Teams ao vivo (ex.: `MicMuteOnStart`) deixa o mudo do Teams valendo.
- Ligado numa reunião sem microfone, abre o do Teams se houver, senão o padrão para chamadas.
- O microfone aberto pela regra não cai no padrão quando o dispositivo some (`fallback: false`).
- Nos primeiros 3 s, com o Teams já no microfone, nada é dado como retido (`VoiceOff.None`, clique é mudo comum); "Teams sem
  microfone" só aparece quando ele não o tem.
- Na tela, além do botão e do alerta da barra flutuante, o motivo aparece na faixa de aviso da janela (menor prioridade). O botão da
  janela aparece desligado quando o Teams retém a voz; nenhum dos quatro arquivos reservados foi tocado.
- O `metadata.json` de uma gravação assim tem `mic_device` = "meeting microphone".
- macOS: a regra do microfone vale (o Core Audio diz quem o usa); o mudo não é lido (`ReadMuteButton` devolve null).

Correções da validação independente:
- Pausa: `ICaptureSource.CatchUp` entrega o silêncio devido antes de `TrackRecorder.Paused` mudar.
- Parar: a hora da parada vale desde o pedido (`RecordingSession.AskStop`), e o excesso das faixas é cortado; espera-se o tick do
  dispositivo por no máximo 1 s (`MeetingMicrophone.LeaveLimit`). `SwitchedSource.Open` não segura trava enquanto o dispositivo
  abre. O botão de mudo é lido à parte: leitura presa não impede soltar o microfone, e "mudo" expira em 10 s.
- Leitura dos microfones que falhou é `null` e mantém o estado; dispositivo já usado na gravação volta em 1 s. No macOS, lista de
  processos vazia conta como falha (o código nativo não informa o erro).
- Várias chamadas: lê o botão de todas; mudo só quando todas as lidas dizem mudo (`MeetingMute.Overall`).
- Teams esperando a chamada não segura a reunião de outro app. Áudio do Teams ilegível conta como aberto, salvo se a última leitura
  disse que não havia.
- Segunda validação: o excesso das faixas é medido pelo relógio que para na suspensão (dormir logo depois de parar apagava o áudio);
  a chamada do Teams que esperava continua esperada depois da reunião de outro app.
- App: sair pela mão salva antes o que falta e pergunta se sobrar; cada salvamento é tentado, mesmo que outro falhe.

Não verificado (precisa de reunião real):
- Que o botão é `microphone-button` e o texto exato dele. Decidem os nomes que dizem uma ação, em inglês e em português
  (`MeetingMute.Muted`: "Ativar mudo", "Desativar mudo" e variações com microfone e som). Qualquer outro nome ou idioma é
  desconhecido, e a voz é gravada. O sentido do toggle não é usado: lido ao contrário, silenciaria o usuário enquanto fala. O log
  traz as propriedades lidas a cada mudança (`meeting microphone button:`). O usuário decidiu seguir sem essa conferência.
- A leitura por UI Automation (`GetCurrentPropertyValue`) e o comportamento do elemento com a janela minimizada.
- WASAPI real abrindo e fechando no meio da gravação; que o Teams não perde o microfone.
- macOS em execução: só compilado; os dispositivos por processo do Core Audio não foram conferidos.
