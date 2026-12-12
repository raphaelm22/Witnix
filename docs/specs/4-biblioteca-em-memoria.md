---
title: Biblioteca em memória
status: done
plan: docs/specs/plan.md#4
baseline: c30c60e66a99e5c66787341b5f8a5cba858dd10d
---

## Intent
A lista relê o `metadata.json` de todas as gravações na thread da UI a cada mudança de estado do Host, inclusive
progresso de job. Carregar fora da thread da UI, guardar em memória (incluindo os nomes dos participantes, que a
lista do item 7 vai mostrar) e reler só o que mudou. Sem mudança visual.

## Code map
- `src/Witnix.App/ViewModels/MainViewModel.cs` (`UpdateQueueStatus`, `ReloadRecordings`, `OnRecordingChanged`), `RecordingItem.cs`
- `src/Witnix.Core/Recordings/` · `redesign/tecnico.md` D4 e achado A2

## Boundaries
- Cache só em memória; sem índice em disco, sem mudança de contrato IPC nem de formato.
- Participantes = nomes dados em `speaker_names.json`; falantes sem nome não entram.
- Valem as regras dos itens 1 e 19: leitura na UI sem retry; não lido não é ausente.

## Edge cases
| Caso | Esperado |
|---|---|
| Mudança de estado do Host sem gravação alterada | nenhuma leitura de disco |
| Uma gravação alterada, criada ou excluída | só ela é relida |
| Mudança que chega durante a carga inicial | não se perde nem é sobrescrita pelo dado velho |
| Metadata ou nomes presos | mantém o que tinha; a gravação não some |
| Busca, seleção e "abrir esta gravação" antes de a carga terminar | funcionam ao terminar |
| 500 gravações | a janela não trava na abertura |

## Acceptance
- Com 500 gravações sintéticas, mudança de estado não lê disco e a carga não roda na thread da UI (teste + medição antes/depois).
- Suíte verde sem afrouxar testes.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Cobertura das linhas alteradas em Core ≥80%. Sem testes pesados de GPU.

## Implementation notes
- Sem camada nova: o cache é o `RecordingData` (imutável) de cada `RecordingItem`. `Refresh` lê e mostra;
  `Show` só mostra, sem disco (mudança de estado e de idioma).
- A carga inteira roda em `Task.Run` (com retry, fora da UI). Mudanças que chegam durante a carga ficam numa fila
  e são relidas depois de aplicada a lista; só a última carga vale.
- A gravação que parou é relida quando o Host volta a ocioso (além do aviso dele), para o título não voltar à data.
- Arquivo preso fica marcado como não lido e é tentado de novo na próxima mudança de estado. Metadata nunca lido
  entra na lista com a data do nome da pasta.
- Consequência: alteração feita por fora, sem aviso do Host (ex.: apagar no Explorer), só aparece ao reabrir ou
  trocar a pasta. Uma gravação nova não relê mais as outras.
- Medição (500 sintéticas, headless, janela aberta, cache de disco quente, 3 rodadas), antes -> depois:
  mudança de estado 37-46 ms -> 9-10 ms, sem leitura de disco; carga 162-346 ms -> 72-172 ms; maior espera de um
  job na UI durante a abertura 153-348 ms -> 86-216 ms (o que resta é montar e desenhar a lista; a 1ª rodada tem JIT).
- Verification: build Release sem avisos; 451 testes, 0 falhas, 21 ignorados. Core não mudou (cobertura n/a).
  Link NativeAOT não verificado: a máquina não tem o VC++ Build Tools.
- Adiado: uma carga que lança exceção deixa a lista antiga e a busca em falha.
- Adiado: mudanças feitas por fora do app só aparecem ao reabrir (recarregar ao reativar a janela entra no item 6).
- Adiado: gravação sem metadata no momento da carga fica incompleta até a próxima mudança de estado.

## Revisão (Argos, 3a rodada, 2026-12-12): nenhum fix; 436 passaram, 0 falhas, 21 ignorados
Adiados: rename durante a carga com metadata preso no fim dela mostra o título antigo até a próxima mudança; sugestões de
nome não incluem um arquivo preso na carga; se o rename falhar, o texto digitado fica e um rename de fora não aparece;
arquivo preso para sempre é relido a cada mudança de estado.
