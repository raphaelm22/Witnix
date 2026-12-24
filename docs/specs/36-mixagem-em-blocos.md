---
title: Terminar uma gravação longa sem ocupar gigabytes de memória
status: review
plan: docs/specs/plan.md#36
baseline: 0d96ceb
---

## Intent
Ao parar, o Host carrega todas as faixas inteiras na memória para mixar. O custo cresce com a duração, justamente no processo
que não pode falhar.

## Evidência (medição descartável sobre o baseline, 2026-12-24)
| Entrada | Memória alocada | Pico do processo | Tempo |
|---|---|---|---|
| 1 h, 2 faixas | 1.037 MB | 1.066 MB | 1,5 s |

O crescimento é linear pela leitura do código. Uma reunião de 3 h deve passar de 3 GB (estimativa, não medida).

## Code map
- `src/Witnix.Audio/WavMixer.cs:10-44` (`Mix`: lê tudo, soma, acha o pico, grava)
- `src/Witnix.Audio/AudioFile.cs:26-32` (`ReadWav`: arquivo inteiro em bytes e depois em `float`) e `:122` (`Decode` em blocos)
- `src/Witnix.Audio/Capture.cs:192-205` (chamadas no Stop) · `src/Witnix.Host/HostCore.cs:1233,1294` (recuperação)
- `src/Witnix.Audio/WavJoiner.cs` (modelo: já trabalha em blocos)

## Approach
Duas passadas em blocos: a primeira soma e acha o pico, a segunda soma de novo, aplica o ganho e grava no `.tmp`. Só depois do
arquivo completo ele substitui o destino, como hoje.

## Boundaries
- O arquivo produzido é idêntico, byte a byte, ao de hoje. Guardar a versão antiga no teste para comparar.
- `Normalize.Always`, `Normalize.IfClipping` e a cópia de uma faixa só não mudam.
- Depende do item 28, que junta as chamadas da mixagem num lugar só.

## Edge cases
| Caso | Esperado |
|---|---|
| Faixas de tamanhos diferentes | a menor conta como silêncio no fim |
| Faixa vazia ou só silêncio | sem divisão por zero; ganho 1 |
| Taxas diferentes | `InvalidDataException`, como hoje |
| Cabeçalho desatualizado por uma queda | usa o que há no arquivo, como `ParseWav` |
| Disco cheio na segunda passada | o destino anterior fica intacto e o `.tmp` é apagado |

## Acceptance
- Saída idêntica à atual em testes com 1, 2 e 3 faixas, com e sem ganho.
- Mixar 1 h de 2 faixas aloca menos de 50 MB, e o valor não cresce com a duração.
- O tempo de 1 h não passa do dobro do atual.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Medir a memória com `GC.GetTotalAllocatedBytes` num teste de 1 h sintética.

## Implementation notes
- A saída segue a leitura de antes (`ReadWav`): o tamanho do cabeçalho, quando há um, vale.
- Como isso perderia os últimos segundos depois de uma queda, `FinishTracks` completa o cabeçalho das faixas antes de mixar.
- Todas as faixas vazias agora geram um WAV só com cabeçalho (antes: `FileNotFoundException`).
- Medido em 1 h, 2 faixas: menos de 5 MB alocados; 1,2 a 1,4 s contra 0,9 a 1,1 s da versão em memória.
