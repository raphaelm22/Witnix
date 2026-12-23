---
title: Liberar espaço
status: ready
plan: docs/specs/plan.md#24
---

## Intent
O áudio é o que ocupa disco. Como no "Gerenciar armazenamento" do WhatsApp, o usuário vê o que pesa, apaga o áudio e fica com transcrição e notas.

## Requisitos
1. Categoria própria **Configurações > Armazenamento**: no topo o espaço total e a parte em áudio; abaixo, a lista das reuniões com nome, data, tamanho e, discreta, a pasta do Witnix em que está. Só a lista rola.
2. Ordenar por maiores ou mais antigas.
3. Selo **Recomendado** quando a transcrição está madura: transcrita, com falantes identificados, fora da fila e com mais de 30 dias.
4. Seleção múltipla, com Shift para um intervalo, "selecionar recomendadas" e o total que será liberado, acima da lista.
5. Duas ações, também acima da lista: **Apagar só o áudio** (principal) e **Apagar a reunião inteira**.
6. A confirmação diz o que se perde: ouvir, transcrever de novo e continuar a gravação.
7. Depois, a reunião mostra "Áudio apagado em {data}" no lugar do player.

## Boundaries
- Nada é apagado automaticamente.
- Apagar o áudio remove `mic`, `system` e `combined`; transcrição, notas, screenshots, nomes e perfis de voz ficam.
- Usa a Lixeira, com as regras da spec 6. A tela avisa que o espaço só é liberado ao esvaziá-la.
- O Host faz a exclusão; o contrato IPC sobe de versão.

## Edge cases
| Caso | Esperado |
|---|---|
| Gravando, na fila ou transcrevendo | não selecionável |
| Sem transcrição | alerta na linha; pode apagar, com um aviso mais forte na confirmação |
| Arquivo em uso pelo player | o app solta antes; se seguir preso, nada muda e há erro |
| Um item falha | os outros seguem; a lista reflete o disco |
| Sem Lixeira (rede, pendrive) | pergunta "Excluir definitivamente?" |
| Reunião sem áudio | player, "Continuar" e MCP se comportam sem erro |

## Acceptance
- Depois de apagar o áudio, a reunião continua na lista, na busca e no MCP, com texto e notas.
- O total anunciado bate com o tamanho dos arquivos movidos.

## Verification
- `dotnet test --solution Witnix.slnx -c Release`, com a chamada ao Shell substituída.
- Conferir que o TalkTrack abre a pasta sem áudio sem tratá-la como sobra de crash.

## Decisões
- Apagar manda para a Lixeira (usuário, 2026-12-22).

## Para depois
- Depois desta entrega, vale oferecer "compactar para MP3" como meio-termo?
