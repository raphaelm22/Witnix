---
title: Todo modelo baixado tem revisão e hash fixados no código
status: review
plan: docs/specs/plan.md#39
baseline: 0d96ceb
---

## Intent
`ModelStore` promete revisões fixas ("a model update upstream never changes what this build runs") e verificação de cada arquivo. O
PLDA, usado para identificar falantes, foge da regra: vem da branch `main`, e o hash usado para conferir é o que o próprio
servidor informa. Uma mudança no repositório de origem altera a diarização sem mudança no Witnix.

## Evidência (só leitura do código)
- `ModelStore.cs:121` baixa `CommunityRepo` em `"main"`.
- `:191` pega o hash da resposta da API. Arquivo fora do LFS não traz hash e fica sem conferência.
- O comentário de `:172-173` diz que esses são conferidos pelo tamanho, mas `DownloadAsync` (`:235-245`) só confere hash.

Não é uma falha explorável por si: exigiria controlar o repositório de origem ou a conexão HTTPS. É uma garantia que o
comentário dá e o código não cumpre.

## Code map
- `src/Witnix.Worker/Models/ModelStore.cs:19-44` (constantes), `:66-80` (`PldaPaths`), `:100-125`, `:172-246`

## Approach
1. Fixar a revisão do repositório do PLDA e o SHA-256 de `xvec_transform.npz` e `plda.npz`, como já é feito com a segmentação.
2. `DownloadRepoAsync` passa o tamanho informado, e `DownloadAsync` o confere quando não há hash.
3. Acertar os comentários ao que o código faz.

## Boundaries
- Quem já baixou o PLDA não baixa de novo se o hash conferir. Se não conferir, baixa a versão fixada.
- O snapshot do cache do Hugging Face, deixado pelo app em Python, continua aceito (`AnySnapshot`).
- O repositório exige token e aceite dos termos: os hashes são calculados por quem tem acesso. Nenhum token entra no código nem nos testes.

## Edge cases
| Caso | Esperado |
|---|---|
| Hash diferente | o arquivo é descartado, com erro claro; a transcrição segue sem falantes, como hoje |
| Tamanho diferente e sem hash | idem |
| `.part` já completo (resposta 416) | é conferido antes de valer |
| Revisão removida da origem | erro de download claro |
| Offline com o modelo já presente | nada é baixado |

## Acceptance
- Nenhum download usa `main`; um teste percorre as revisões e hashes configurados.
- Há teste, com `HttpMessageHandler` falso, para hash errado e tamanho errado.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Um download real do PLDA num perfil vazio, por quem tem o token.

## Implementation notes
- Revisão `3533c8cf8e369892e6b79ff1bf80f7b0286a54ee`; hashes conferidos entre os metadados públicos do Hugging Face e a cópia já
  baixada nesta máquina.
- Cópia com o hash fixado tem preferência (qualquer snapshot do cache do Hugging Face ou a pasta do Witnix). Sem nenhuma, um
  snapshot do cache do Hugging Face com os dois arquivos legíveis é aceito como antes, com uma linha no stderr do Worker (que o
  Host não grava no log). A pasta do Witnix só vale com o hash fixado. Arquivo preso ou link quebrado conta como não usável.
- Corrigido junto: com hash errado, o `.part` era apagado ainda aberto e, no Windows, sobrava com erro de "arquivo em uso".
- Não verificado: download real do PLDA com token num perfil vazio.
