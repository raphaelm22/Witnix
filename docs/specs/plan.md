---
title: Repaginada do layout do Witnix
source: docs/specs/redesign/ (brief.md, fatias-e-aceite.md, tecnico.md, prototipo.dc.html)
arch: ""
status: active
updated: 2026-12-24
---

Protótipo aprovado: https://claude.ai/artifact/TFSf2EhPLVossbPhTsPYZz (cópia em `redesign/prototipo.dc.html`).
Critérios de aceite: `redesign/fatias-e-aceite.md` (F1..F11). Decisões técnicas: `redesign/tecnico.md` (D1..D7).

## Decisões do usuário
Pastas virtuais · lista à esquerda · gravação nova em "Sem pasta" · design system proposto · excluir vai para a Lixeira ·
visão Pastas com dois painéis e divisor arrastável · lupa que filtra só a lista (pasta, título, pessoas, tags), separada do Ctrl+K.

**Assumido, a confirmar** (muda só o item indicado):
- Atalho do filtro: `Ctrl+Shift+F`, porque `Ctrl+F` já é Localizar na conversa (item 16).
- Sem "Desfazer" ao excluir na v1; a restauração é pela Lixeira (item 6).
- Sem Lixeira disponível, perguntar antes de excluir definitivamente (item 6).
- Participantes e tags marcados: vale qualquer um; entre grupos, todos (item 16).
- Largura padrão da barra 320 px, mantendo a de quem já ajustou (item 7).

## Pipeline
| Stage | How | Agent · model | Gate |
|---|---|---|---|
| Code | `/squad:dev` na branch `feat/<n>-<slug>` | hefesto · sonnet | — |
| Quality (in Review) | `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build` · cobertura com `Microsoft.Testing.Extensions.CodeCoverage` (medir a base no item 1) · Stryker em metadata, pastas e exclusão (spike no item 1) · CA1502 só como aviso | — | build sem aviso e suíte verde · ≥80% das linhas alteradas em Core/Host · nenhum mutante sobrevivente sem explicação · correção de bug começa por teste que falha · duplicação: dropped, sem ferramenta |
| Review | review lenses on diff | argos · opus | until no *fix* after triage |
| Integrate | PR para `main`, CI `ci.yml` (build, testes, pack) | — | push: ask · PR: ask · merge: ask |
| Deploy | tag `vX.Y.Z-beta.N` no fim das ondas 2 e 4 (`release.yml`); versão estável no fim | — | manual (usuário); por item: dropped |
| Validate | `pwsh build/pack.ps1 -Step publish`, abrir o exe em perfil isolado, conferir os ACs; capturas nos dois temas, pt-BR e en, 1240x800 e 960x600 | argos · opus | ❌ → volta para Code; arraste real e Lixeira têm checklist manual |

**Build mode:** standard
**Merge triggers deploy:** no (só a tag `v*` publica)
**Shared:** canal beta, canal estável
**Rollback:** publicar uma versão nova com a correção ou o revert; a anterior fica nos releases do GitHub. Gravações não mudam de lugar.
**Access:** secrets do GitHub Actions; nada local.
**Atenção:** a GPU é compartilhada; perguntar antes de testes pesados de transcrição ou diarização.

## Items
| # | Item | Wave | Depends on | Parallel with | Repo · owner | ADRs | Size | Stage | Loops | Flag | Spec |
|---|---|---|---|---|---|---|---|---|---|---|---|
| 1 | Escrita segura do metadata: nome e tags postos durante a gravação não se perdem (F1) | 1 | — | 2,3,4,5 | witnix | novo (D2) | M | done | 4 | | 1-escrita-segura-metadata.md |
| 2 | Separar a janela em `SidebarView` e `RecordingHeaderView`, sem mudança visual | 1 | — | 1,4,5 | witnix | | P | done | 0 | | 2-separar-janela.md |
| 3 | Design system grafite/violeta, com teste de contraste (F2) | 1 | — | 1,4,5 | witnix | | M | done | 0 | | 3-design-system.md |
| 4 | Biblioteca em memória: carga fora da UI, medição com 500 gravações | 1 | — | 1,2,3,5 | witnix | | M | done | 2 | | 4-biblioteca-em-memoria.md |
| 5 | Spike Lixeira (`IFileOperation`: OneDrive, rede, arquivo aberto, acima da cota) | 1 | — | 1-4 | witnix | | P | done | 0 | | — |
| 6 | Excluir para a Lixeira (F5) | 1 | 1,5 | 3,4 | witnix | | M | done | 1 | | 6-excluir-lixeira.md |
| 7 | Lista em duas linhas, grupos recolhíveis, menu da linha (F3) | 2 | 2,3,4 | 8,9,10 | witnix | | M | done | 2 | | 7-lista-duas-linhas.md |
| 8 | Cabeçalho compacto, player fixo, tempo de fala (F4) | 2 | 2,3 | 7,9,10 | witnix | | M | done | 0 | | 8-cabecalho-compacto.md |
| 9 | Atribuir pasta: modelo de dados, "Mover para...", Desfazer (F6 parte) | 2 | 1,4 | 7,8,10 | witnix | novo (D1) | M | done | 1 | | 9-atribuir-pasta.md |
| 10 | Spike arraste em dois ListBox, publicado com NativeAOT | 2 | — | 7,8,9 | witnix | | P | done | 0 | | — |
| 11 | Visão Pastas: alternância, dois painéis, divisor (F6) | 3 | 7,9,10 | 12,13 | witnix | | G | done | 1 | | 11-visao-pastas.md |
| 12 | Pastas no MCP (F9) | 3 | 9 | 11,13 | witnix | | P | done | 0 | | 12-pastas-mcp.md |
| 13 | Busca global Ctrl+K: títulos, notas, tags, agrupada (F11) | 3 | 4,9 | 11,12 | witnix | | M | done | 0 | | 13-busca-global.md |
| 14 | Lote e menus: Mover, Tag, Excluir (F8 parte) | 4 | 6,7,9 | — | witnix | | M | done | 1 | | 14-lote-menus.md |
| 15 | Gerir pastas: subpastas, renomear, mover, apagar (F7) | 4 | 11 | — | witnix | | M | done | 1 | | 15-gerir-pastas.md |
| 16 | Lupa: filtrar a lista por pasta, título, pessoas, tags (F10) | 4 | 4,7,11 | — | witnix | | M | done | 1 | | 16-lupa-filtro.md |
| 17 | Arrastar e soltar gravações (F8.1, F8.2) | 5 | 10,11 | 18 | witnix | | M | done | 1 | | 17-arrastar.md |
| 18 | Acabamento: recolher barra, horas clicáveis nas notas, screenshots e docs | 5 | 8,11 | 17 | witnix | | M | done | 1 | | 18-acabamento.md |
| 19 | Arquivo preso não é arquivo corrompido: não apagar perfis de voz nem configurações | 1 | — | 2,3,4,5 | witnix | | P | done | 0 | | 19-arquivo-preso-perfis-de-voz.md |
| 20 | Arrastar e soltar pastas (F8.1) | 5 | 15,17 | 18 | witnix | | P | done | 0 | | 20-arrastar-pastas.md |
| 21 | Prompts depois da reunião: vários, nunca, perguntar ou sempre | 9 | — | — | witnix | | G | integrate | 1 | | 21-prompt-pos-reuniao.md |
| 22 | Copiar notas formatadas | 6 | — | 23 | witnix | | P | integrate | 2 | | 22-copiar-notas.md |
| 23 | Ocultar o Witnix no compartilhamento de tela | 6 | — | 22 | witnix | | P | integrate | 1 | | 23-ocultar-no-compartilhamento.md |
| 24 | Liberar espaço: apagar o áudio ou a reunião | 8 | — | — | witnix | | M | integrate | 2 | | 24-liberar-espaco.md |
| 25 | Barra flutuante de gravação | 7 | 23 | — | witnix | | M | integrate | 2 | | 25-barra-flutuante.md |
| 26 | Copiar notas: formatado, sem formatação ou como Markdown | 10 | 22 | — | witnix | | P | done | 2 | | 26-opcoes-de-copia.md |
| 27 | Escrever e formatar as notas sem ver Markdown, com barra de formatação | 11 | 26 | — | witnix | | G | review | 0 | | 27-editor-de-notas.md |
| 28 | Recuperação segura: uma gravação ruim não impede abrir, e os dois microfones voltam | 12 | — | 29,30,32 | witnix | 01,02 | M | integrate | 1 | | 28-recuperacao-segura.md |
| 29 | Falha de escrita no disco aparece durante a gravação | 12 | — | 28,30,32 | witnix | 01 | M | integrate | 1 | | 29-falha-de-escrita-visivel.md |
| 30 | Captura se refaz: som do sistema que para e suspensão do computador | 12 | — | 28,29,32 | witnix | 01 | M | integrate | 1 | | 30-captura-se-refaz.md |
| 31 | Host não cai nem emudece: pipe, fila de jobs e timers | 12 | — | 29,30 | witnix | 01,02 | M | integrate | 1 | | 31-host-nao-cai-nem-emudece.md |
| 32 | Host distingue o app de uma ferramenta de IA | 12 | — | 28,29,30 | witnix | 03 | P | integrate | 1 | | 32-tipo-de-cliente.md |
| 33 | App percebe a queda do Host e se reconecta | 13 | 28,32 | 34 | witnix | 01,03 | G | integrate | 1 | | 33-app-percebe-queda-do-host.md |
| 34 | Escritor único para transcrição, nomes e perfis de voz | 13 | 31 | 33 | witnix | 04 | M | integrate | 1 | | 34-escritor-unico-transcricao.md |
| 35 | Parar e sair com arquivo preso ou disco cheio | 13 | 28,29 | 34 | witnix | 02,03 | P | integrate | 1 | | 35-parar-e-sair-com-falha.md |
| 36 | Mixagem em blocos | 14 | 28 | 37,38,39 | witnix | 01 | P | integrate | 1 | | 36-mixagem-em-blocos.md |
| 37 | Worker compartilhado: cancelar não derruba a transcrição ao vivo | 14 | 31,34 | 36,38,39 | witnix | 01,05 | M | integrate | 1 | | 37-worker-compartilhado.md |
| 38 | Busca por significado sem carregar a biblioteca inteira | 14 | — | 36,37,39 | witnix | | P | integrate | 1 | | 38-busca-semantica-memoria.md |
| 39 | Revisão e hash fixos para todos os modelos | 14 | — | 36,37,38 | witnix | 09 | P | integrate | 1 | | 39-revisao-fixa-dos-modelos.md |
| 40 | Dividir o HostCore por responsabilidade | 15 | 28,31,32,34,35,37 | — | witnix | 02 | G | integrate | 1 | | 40-dividir-hostcore.md |
| 41 | Documento de arquitetura atualizado | 16 | 33,37,40 | — | witnix | 04,05 | P | integrate | 0 | | 41-documento-de-arquitetura.md |
| 42 | O microfone da gravação segue o do Teams | 14 | 30,35 | — | witnix | 01 | M | integrate | 2 | | 42-microfone-segue-o-teams.md |
| 43 | Worker lento, aviso do job, cancelamento, registro do microfone e pastas presas | 17 | 31,42 | — | witnix | | M | review | 0 | | — |
| 44 | Transcrição leve (TinyASR) para computador sem GPU, com escolha guiada | 18 | — | — | witnix | 08,16 | G | integrate | 1 | | 44-transcricao-leve.md |
| 45 | Rascunho ao vivo, refeito com melhor qualidade depois da reunião | 19 | 44 | — | witnix | 08 | M | integrate | 1 | | 45-rascunho-ao-vivo.md |

Onda 4 toca toda a barra lateral: integrar em sequência 14, 15, 16.

**Cortes possíveis:** 18, depois o tempo de fala do 8, depois 17 ("Mover para..." já cobre mover).

## Critical path
1 → 9 → 11 → 15 → 17 (riscos a provar cedo: 5 e 10)

## Log
- 2026-12-12 plano criado (Hermes; Atena, Dédalo e Argos como subagentes). Gates de push/PR/merge no padrão `ask`.
- 2026-12-12 Argos reproduziu em teste temporário (5/5) a perda de nome, tag e `folder` no Stop e na recuperação (item 1).
- 2026-12-12 item 1, loop 1: a revisão achou que excluir durante a junção de uma parte pendente recria a gravação, e que a UI podia travar com metadata preso.
- 2026-12-12 item 1, loop 2: premissa falsa no loop 1 ("a UI só lê por RecordingItem.Refresh"); outras leituras na thread da UI ainda repetiam por 0,9 s.
- 2026-12-12 item 1, loop 3 (último): premissa dos loops anteriores, "basta corrigir o ponto apontado", era falsa; agora se auditam todas as telas que devolvem ao Host o que leram.
- 2026-12-12 item 1 bloqueado no limite de 3 loops. 4a revisão: gates ok (390 testes, 85,5%); 1 fix confirmado em RecordingViewModel.SaveSpeakerNamesAsync (sem nova tentativa quando o arquivo está preso). Aguardando decisão do usuário.
- 2026-12-12 item 1: usuário liberou um 4o loop, só para o nome de falante não salvo.
- 2026-12-12 item 1, loop 4 revisado: 391 testes ok; 2 fix na nova tentativa (antiga sobrescreve nome mais novo; uma exceção deixa a repetição travada). Aguardando decisão do usuário.
- 2026-12-12 item 1: usuário aprovou retirar a nova tentativa; código idêntico ao revisado (390 testes ok, 85,5%). Nome de falante com arquivo preso fica como limitação conhecida.
- 2026-12-12 item 1: PR #48 integrado na main (CI verde, auto-merge do usuário). Falta validar no app; NativeAOT não compila na máquina local.
- 2026-12-12 item 19 criado a pedido do usuário (risco antigo achado na revisão do item 1) e iniciado antes do visual novo.
- 2026-12-12 item 19: PR #49 integrado na main (CI verde). Falta validar no app, junto com o item 1.
- 2026-12-12 itens 1 e 19 concluídos: o usuário testou no app (build Release local, não NativeAOT).
- 2026-12-12 item 2 integrado (PR #50). Item 3 aprovado pelo usuário; no tema claro a diferença é quase só nas vozes, a mudança visível vem nos itens 7, 8 e 11.
- 2026-12-12 item 4, loop 1: a nova tentativa em arquivo preso recarregava a gravação aberta e podia apagar o nome sendo digitado.
- 2026-12-12 item 4, loop 2: premissa falsa no loop 1 ("deixar de ser não lido é uma mudança"); só recarregar a tela quando o conteúdo mudar.
- 2026-12-12 item 3 integrado (PR #51). Item 4 passou na 3a revisão.
- 2026-12-12 correção: as linhas dos itens 5, 10 e 12 tinham herdado por engano o estágio e a spec do item 2. Itens 5 e 8 iniciados em paralelo ao 7.
- 2026-12-12 item 5 concluído: a Lixeira funciona em disco local; o item 6 precisa checar a cota antes (o sink não detecta). PR #52 (item 4) integrado.
- 2026-12-12 item 8 passou na revisão (446 testes, 0 falhas), commit ec7dcfd em feat/8-cabecalho-compacto. Adiados: caixa de tag apertada em 960 px; vozes podem ficar recolhidas se a lista sumir; seta da voz sem nome de acessibilidade.
- 2026-12-12 item 7, loop 1: clicar na margem do cabeçalho de grupo selecionava o cabeçalho e o Delete deixava de agir.
- 2026-12-12 item 10: spike compila em NativeAOT e passa nos testes automáticos; falta o arraste real com o mouse.
- 2026-12-12 item 7, loop 2: a cor do avatar na lista podia diferir da cor na página da gravação.
- 2026-12-12 item 10 concluído: o usuário testou o arraste em NativeAOT, os quatro casos passaram.
- 2026-12-12 itens 7 e 8 juntos (6cd10ac) e a caixa de tag corrigida; NativeAOT aberto para o usuário aprovar.
- 2026-12-12 item 8: a pedido do usuário o filtro da conversa voltou para cima das falas; a primeira fala começa em 37,4% em 1240x800 (meta 35%, aceita a mudança de meta por esse pedido).
- 2026-12-12 itens 7 e 8 aprovados pelo usuário no app NativeAOT. Itens 6 e 9 iniciados.
- 2026-12-12 PR #53 (itens 7 e 8) integrado na main. Itens 6 e 9 parados pelo limite de uso e retomados.
- 2026-12-12 item 6, loop 1: exclusão definitiva falhava com job segurando o áudio; margem de cota; job cancelado não voltava para a fila.
- 2026-12-12 item 9, loop 1: "Sem pasta" virava o padrão ao digitar um trecho do rótulo.
- 2026-12-13 itens 6 e 9 juntos na branch feat/6-9-lixeira-pastas (contrato IPC 15; 556 ok, 0 falhas); NativeAOT para o usuário aprovar.
- 2026-12-13 itens 6 e 9 aprovados pelo usuário no app NativeAOT. Item 11 iniciado.
- 2026-12-13 PR #54 (itens 6 e 9) integrado na main.
- 2026-12-13 item 11, loop 1: o Excluir do cabeçalho podia excluir outra gravação que não a aberta.
- 2026-12-13 item 11: melhorias da Íris (nova pasta, puxador, dicas) revisadas sem defeito (964b10d, 9/10 linhas de Host cobertas). Busca cortada em 960 px fica para o item 18.
- 2026-12-13 item 11: PR #55 aberto. Itens 12 e 13 iniciados em paralelo.
- 2026-12-13 PR #55 (item 11) integrado na main.
- 2026-12-13 PR #56 (item 12) integrado na main.
- 2026-12-13 item 17 adiantado a pedido do usuário (só gravações; pastas ficam para depois do 15). Aprovado no app NativeAOT; "Mover para…" continua no menu.
- 2026-12-13 PR #57 (itens 13 e 17) integrado na main. O arraste de pastas virou o item 20, depois do 15.
- 2026-12-13 item 14 aprovado pelo usuário no app NativeAOT. No mesmo PR, a pedido dele: título "Todas as gravações" numa linha só e margem lateral nos menus e listas suspensas.
- 2026-12-13 PR #58 (item 14) integrado na main.
- 2026-12-13 item 15 revisado e aprovado pelo usuário no app NativeAOT. No mesmo PR: menu das caixas de texto traduzido.
- 2026-12-13 PR #59 (item 15) integrado na main.
- 2026-12-13 item 16 aprovado pelo usuário no app NativeAOT; painel refeito como o protótipo; o bloco de tags do rodapé fica (F10.5 não aplicado).
- 2026-12-13 item 16, limites conhecidos para o item 18: busca de participante lenta com centenas de pessoas (cerca de 1 s por tecla com 400); foco perdido ao fechar o painel aberto por Ctrl+Shift+F.
- 2026-12-14 PR #60 (item 16) integrado na main. Item 20 aprovado pelo usuário no app NativeAOT e revisado sem defeito.
- 2026-12-14 PR #61 (item 20) integrado na main; o CI do merge (137) falhou num teste instável que já existia, corrigido no PR do item 18.
- 2026-12-14 item 18 aprovado pelo usuário no app NativeAOT. Hora do dia nas notas não vira botão (decisão do usuário).
- 2026-12-14 PR #62 (item 18) integrado na main. Os 20 itens do plano estão concluídos.
- 2026-12-22 itens 21-25 criados (Atena e Calíope) a partir da comparação com o Yogurt. Decisões do usuário: ferramenta de IA escolhida nas configurações; prompt em nunca/perguntar/sempre; áudio apagado vai para a Lixeira; mini janela também com o app na bandeja. Ondas 6 a 9, na ordem 22 e 23, 25, 24, 21.
- 2026-12-22 usuário viu o protótipo: a "mini janela" passa a se chamar barra flutuante, ocultar sem X, e vários prompts à escolha (itens 21 e 25).
- 2026-12-22 item 22 iniciado em worktree (`feat/22-copiar-notas`, base 18dd7a9).
- 2026-12-22 item 22, loop 1: imagens sobravam em títulos, item de lista perdia o marcador, erro da área de transferência podia fechar o app.
- 2026-12-22 item 22, loop 2: premissa falsa no loop 1 ("apagar o bloco que só tem imagem"): o bloco do Markdig alcança a tabela logo abaixo; agora só se apagam as imagens. 3a revisão sem achado alto ou médio; 877 testes ok; NativeAOT publicado. Adiados (baixa): imagem na borda de um negrito, marcador dentro de citação, texto recuado após item só com imagem, "---" logo após item só com imagem vira título, notas só com imagens copiam só o cabeçalho. Falta colar no Teams, Word, Outlook e Bloco de Notas, e no macOS.
- 2026-12-22 item 22: colagem conferida pelo usuário no Word ("Manter formatação original" mantém tudo; "Mesclar formatação" descarta tamanhos e cores). Teams, Outlook, Bloco de Notas e macOS sem teste; o usuário pediu o PR assim mesmo, sem definir fonte.
- 2026-12-22 item 23 (base 18dd7a9): revisão achou um save atrasado que reexibia as janelas e uma listagem de janelas que podia parar no meio; corrigidos, 854 testes ok. Falta integrar e testar no Teams e no Zoom. Menus e dicas podem aparecer por até 10 ms (registrado na spec).
- 2026-12-22 item 25 iniciado fora da ordem das ondas, a pedido do usuário, na branch feat/25-barra-flutuante (worktree), empilhada na do item 23 (PR #78 aberto); base 008dbf1.
- 2026-12-22 item 25, loop 1: a revisão achou alerta de microfone mudo errado, barra piscando antes do aviso da gravação automática e barra podendo sair na captura de janela.
- 2026-12-22 item 25, loop 2: estados do Host publicados em ordem; barra solta fora da tela volta para dentro; contrato IPC 19 (o 18 é do item 24). 892 testes, 0 falhas. Adiados: clique no mudo pode ser desfeito por um estado em voo; parar pela barra não mostra o erro nem "descartada: curta demais"; alerta de áudio do sistema só quando nada chegou; no macOS clicar na barra ativa o app. Falta integrar e validar no app.
- 2026-12-22 item 24 iniciado fora da ordem das ondas, a pedido do usuário, na branch feat/24-liberar-espaco (worktree); base 18dd7a9.
- 2026-12-22 item 24, loop 1: a revisão achou que uma exclusão pela metade deixava "Transcrever de novo" sobrescrever a transcrição completa com só o microfone; a cota da Lixeira era conferida por arquivo, não pelo conjunto.
- 2026-12-22 item 24, loop 2: metadata novo `audio_deleted_files` para a restauração pela Lixeira valer mesmo com faixa que já faltava antes; achados corrigidos, 896 testes, 0 falhas. Falta integrar e validar no app (envio real à Lixeira não testado).
- 2026-12-23 itens 26 e 27 criados a pedido do usuário, com protótipo da Íris (`notas/prototipo.html`). Decisões dele: notas sempre formatadas, sem texto cru; copiar sem formatação e como Markdown; Ctrl+B é negrito com o foco nas notas. Componente: Mavalonia, à espera de tarefas e imagens no editor (issue mlidbom/Mavalonia#1).
- 2026-12-23 item 26, loop 1: a revisão achou que o texto puro perdia linhas como `[Ana]: aprovado` e que o sinal de salvo não tinha nome para leitor de tela; corrigidos, com teste. A cópia formatada também perde essas linhas, desde antes: fica para depois.
- 2026-12-23 item 26, loop 2: a segunda revisão achou `[Ana][Bia]` sem o primeiro colchete no texto puro; corrigido, com teste.
- 2026-12-23 PR #85 (item 26) integrado na main.
- 2026-12-23 item 27 iniciado no worktree `.claude/worktrees/27-editor-de-notas`, branch `feat/27-editor-de-notas`, baseline 1c5436c. Decisão do usuário: não esperar o autor do Mavalonia; pacote do nosso fork em `build/nuget` (exceção à regra das duas semanas) e duas etapas, a leitura atual ficando até o editor mostrar imagens.
- 2026-12-23 item 27, etapa 1 implementada (1199 testes, 1174 ok, 25 ignorados, 0 falhas); publica em NativeAOT sem aviso novo e a variante de Mac compila. Falta o usuário testar no app: tecla morta, emoji, colar do Word e do Teams, Narrador.
- 2026-12-23 item 27, etapa 1 integrada (PR #88). Depois, na branch `fix/notas-mesma-aparencia`: a leitura das notas ganhou as medidas do editor, para o texto não se mexer nem parecer mudar de fonte ao clicar. Seguem pendentes os testes à mão.
- 2026-12-22 item 21 iniciado no worktree `.claude/worktrees/21-prompt-pos-reuniao`, branch `feat/21-prompt-pos-reuniao`, baseline 18dd7a9 (main + specs 21-25; os PRs 77-79 e o item 25 ainda não estão integrados).
- 2026-12-22 item 21, loop 1: depois de um prompt com erro, fechar o erro ou excluir a gravação lançava exceção; "Nunca" não parava execuções já na fila; disparo e cancelamento sem teste efetivo.
- 2026-12-22 item 21 passou na 2a revisão (892 testes, 867 ok, 25 ignorados, 0 falhas). Só o Claude Code entra na lista; Codex e Gemini CLI não garantem zero ferramentas. O `claude -p` lia `@arquivo` vindo do stdin mesmo com `--tools ""`: o `@` é trocado na entrada e restaurado na saída (reconferir ao atualizar a CLI). Retranscrever não dispara o prompt (a confirmar).
- 2026-12-22 item 21, adiados (baixos): de "Sempre" para "Perguntar", a execução que esperava na fila é descartada sem perguntar; detalhe do erro pode mostrar `＠`; `＠` original no texto volta como `@`; esperas sem limite de tempo em PromptTests; sem teste para o aviso ao encerrar o app. Fora do item: a suíte App.Tests chega a 8,5 GB de memória (já na base).
- 2026-12-24 itens 28 a 41 criados a partir de uma revisão de arquitetura, a pedido do usuário: só specs, para outras pessoas aplicarem. Cada spec diz o que foi reproduzido em teste e o que é só leitura do código. Os itens 29, 30, 32 e 34 sobem a versão do contrato IPC: quem integrar depois ajusta o número.
- 2026-12-24 revisão, menores e sem spec: `Witnix.Mcp --home` lê o perfil indicado, mas fala com o Host do perfil padrão; desregistrar o Witnix do Codex deixa para trás subtabelas como `[mcp_servers.witnix.env]`; registrar no VS Code apaga os comentários do `mcp.json` (há uma cópia `.witnix.bak`).
- 2026-12-24 implementação dos itens 28 a 41 autorizada pelo usuário, todos na branch `feat/revisao-28-41` (worktree `.claude/worktrees/rev-int`). Faixas: A = 28, 36, 38, 39; B = 31, 34, 37; C = 32, 30, 29; depois 33 e 35; por fim 40 e 41. O contrato IPC sobe uma vez só, para 23, em todas as faixas. As dúvidas em aberto seguem o que as specs assumem.
- 2026-12-24 item 42 criado a partir de um problema relatado pelo usuário (o Teams às vezes fica sem microfone com a gravação automática) e do pedido de não gravar a voz com o Teams mudo. Entra na mesma branch.
- 2026-12-24 itens 28 a 39: três validações em outro modelo, 34 achados corrigidos. Decisões assumidas: com o disco cheio a gravação continua e avisa (29); as capturas de tela seguem sendo escritas pelo app (41); gravações antigas que já perderam os microfones não são refeitas (28).
- 2026-12-24 item 42, loop 1: a validação achou que pausar com o microfone fechado desalinhava as faixas e que parar podia esperar pelo Teams travado; corrigidos, com mais 10 achados. O usuário decidiu seguir sem conferir o botão do Teams numa reunião; se falhar, o log do Host diz o que o botão mostrava.
- 2026-12-24 item 40 integrado na branch: o `HostCore` (2.231 linhas em 5 arquivos) virou 15 classes, nenhuma com mais de 330 linhas.
- 2026-12-24 itens 40 e 42, loop 2: nenhum defeito na divisão do `HostCore`; no 42, suspender o computador logo depois de parar apagava o áudio, e a chamada do Teams se perdia depois de uma reunião de outro app. Corrigidos, com teste. 1.432 testes, 0 falhas, 24 pulados; NativeAOT sem avisos; a variante Mac compila.
- 2026-12-28 item 43 criado a partir dos logs de um computador de trabalho, na branch `fix/worker-lento-e-microfone`. O Worker era morto após 3 min sem avançar, também na CPU, e o job recomeçava do zero: num computador lento falhava nas duas tentativas (a causa exata não se sabe, porque o log não dizia etapa nem dispositivo; agora diz). O aviso saía em inglês, com o nome da pasta, e voltava depois de fechado. Nenhum cancelamento chegava ao outro lado do pipe (faltava `RequestId` em `IpcJson`). Contrato IPC 24.
- 2026-12-28 item 43, pastas: o Windows recusa apagar uma pasta marcada como somente leitura, e isso não passa com o tempo; a marca agora é tirada (reproduzido em teste). Que era essa a marca nas pastas do usuário não foi conferido: se alguma ainda ficar, o log diz o erro, os atributos e o que sobrou nela.
- 2026-12-28 item 43, microfone: o Teams ainda perde o microfone no começo de algumas gravações, mesmo com a regra do item 42, e a causa segue aberta. O log passa a dizer cada microfone que o Teams pega e solta (também antes da gravação), se está mudo no Windows, o padrão para chamadas, e se chega som ao que o Witnix abriu.
- 2026-12-28 item 27: o autor do Mavalonia aceitou as tarefas (PR 2) e fez as imagens no editor. Pacote dele, 0.43.0, no lugar do nosso fork, na branch `feat/notas-visao-unica`. O `Witnix.exe` cresce 15,4 MB, por causa dos diagramas.
- 2026-12-29 item 27, etapa 2 feita na mesma branch, com o tamanho aceito pelo usuário: as notas são lidas e escritas num só lugar, com as imagens; `MarkdownView` saiu. Ficam, da leitura, o título do que um agente acrescentou, o risco nas tarefas feitas, o clique que abre a imagem e a rolagem até uma hora ou o último bloco. Seguem pendentes os testes à mão e no macOS.
- 2026-12-30 itens 44 e 45 criados (Atena) a partir do teste do TinyASR nas reuniões do usuário. Pedido dele: opção leve, e transcrição durante a chamada descartada quando houver GPU, com opções que levem à escolha certa. Confirmado pelo usuário: GPU Intel também conta como GPU; quem atualiza sem GPU fica no Whisper e recebe a sugestão. Não publicar antes de 2027-01-12 (licença Apache 2.0 de 2026-12-29).
- 2026-12-30 onda 18 (item 44) iniciada com `/squad:build`, no worktree `.claude/worktrees/44-transcricao-leve`, branch `feat/44-transcricao-leve`, baseline 30ff6cb. Dois construtores em sequência: motor e Host, depois telas e documentos.
- 2026-12-30 item 44 construído em duas partes, com a branch atualizada sobre a `main` (PRs 103 e 104). AC1 e AC3 a AC7 com prova; do AC2, só a regra, sem gravação na GPU. Nas 14 reuniões do teste, 16,9% de diferença para o Parakeet e 70 min de áudio em 61 s na CPU. O TinyASR não aceita o VAD do app: vai um segundo, de 2,2 MB. "Detectar" baixa 68 MB.
- 2026-12-30 item 44, revisão (outro modelo): 10 achados, todos conferidos no código e aceitos. O grave: melhor qualidade numa reunião continuada com texto ao vivo pendente perdia o começo. Somados dois da sessão: o aviso do modelo pequeno com GPU, e a melhor qualidade usando um modelo pequeno. Loop 1.
- 2026-12-30 item 44, conferência das correções (outro modelo): as 12 valem, com dois defeitos menores, corrigidos com teste: texto do Whisper marcado como Leve, e o "ao vivo" preso no Whisper depois de escolher o idioma. 1.659 testes, 0 falhas, 27 pulados; Windows e Mac sem avisos. Os testes da interface chegam a 12 GB de memória (não medido se já era assim antes). Falta validar: gravação real na GPU (AC2), o app publicado e um antivírus corporativo.
- 2026-12-30 onda 18 (item 44) integrada: PR 106, merge 23897b3, com o sim do usuário e o CI verde (build, testes, instalador). Falta validar no app publicado. A memória dos testes da interface já era alta antes (8,5 GB, segundo a branch local `fix/memoria-dos-testes-do-app`, que não está na `main`).
- 2026-12-30 onda 19 (item 45) iniciada, com o sim do usuário, na branch `feat/45-rascunho-ao-vivo`, baseline 23897b3. Decidido na spec: quem atualiza continua no Whisper ao vivo; o rascunho nunca passa para o Whisper, e sem certeza do idioma é descartado. Dois construtores em sequência: motor e Host, depois telas e documentos.
- 2026-12-30 item 45 construído em duas partes. Simulação ao vivo nos 14 trechos de 5 min, na CPU: rascunho a 17,8% do Parakeet (arquivo inteiro: 16,9%), texto na tela em 18 s na mediana e 35,7 s no pior caso (1 de 1.138 acima de 35 s), 3,6% de um núcleo, 0,3 s para o fim depois de parar.
- 2026-12-30 item 45, revisão (outro modelo): 10 achados, nenhum grave, todos conferidos e aceitos. Nenhum caminho perde texto final nem mistura rascunho com Whisper. Os médios: reunião continuada presa em "está sendo feita", linhas ao vivo que somem depois de parar, checagem de idioma sem fim, mensagem errada quando o download falha, e faltas de teste. Loop 1.
- 2026-12-30 PR 108 na `main` (6b643d9): os testes da interface usam 2,4 GB em vez de 12 GB e levam 5 min em vez de 9.
- 2026-12-30 item 45, conferência das correções (outro modelo): valem, com dois defeitos a mais, corrigidos com teste: uma reunião continuada depois de um rascunho ficava marcada como "falta transcrever", e o leitor de tela não anunciava o recomeço do rascunho. 1.749 testes, 0 falhas, 27 pulados; Windows e Mac sem avisos. Falta validar no app publicado: uma reunião real com o rascunho ligado, com o uso da GPU em zero.
- 2026-12-30 onda 19 (item 45) integrada: PR 109, merge d1b7b71, com o sim do usuário e o CI verde.
- 2026-12-30 itens 44 e 45 validados no app publicado (NativeAOT, commit d1b7b71), num perfil separado, com um trecho de 5 min de uma reunião. Item 44: AC2 na RTX 5070 (texto em 9 s, igual ao do benchmark), Leve em 4,9 s na CPU, "Transcrever de novo com melhor qualidade", e as telas de configuração nos quatro casos, nos dois temas e idiomas; sem GPU foi simulado com o dispositivo em CPU. Item 45, em duas gravações reais (206 s e 65 s, tocadas no computador, microfone mudo): AC1 a AC5 e AC9; fala na tela em 18,5 s na mediana e 29,7 s no pior caso, GPU em 0% durante o rascunho, texto final em 6,9 s (12 s com falantes).
- 2026-12-30 defeito achado na validação, corrigido na branch `fix/idioma-detectado`: com o idioma em "Detectar", o texto final do Whisper era salvo sem idioma (já era assim antes do item 44), e o rascunho seguinte começava no idioma do app, não no da última reunião. Na mesma branch, uma corrida no Worker de mentira dos testes, que fez o CI falhar uma vez: a segunda tentativa podia receber o Worker já encerrado. 1.759 testes, 0 falhas, 28 pulados.
- 2026-12-30 itens 44 e 45, ainda sem teste no app publicado: aviso de troca de idioma com texto já na tela, "Whisper ao vivo" (AC7), reunião longa com voz no microfone, leitor de tela e antivírus corporativo. Achado fora dos itens: os botões de configurações, de tocar e "Mais opções" não têm nome para leitor de tela, e as gravações da lista são lidas com o nome da classe.
- 2026-12-30 nomes para leitor de tela, pedido do usuário, na branch `fix/nomes-para-leitor-de-tela`: além dos três botões e das gravações da lista, a medição achou os botões da janela, os de fechar aviso, os de número, as caixas de texto, os microfones e as linhas de Configurações, das pastas, da conversa e da busca. Todos dizem agora o que fazem ou o que mostram, e um teste abre as janelas e falha se algum controle ficar sem nome ou com o nome da classe. Conferido também pelo UI Automation do Windows, no app aberto num perfil temporário. Falta ouvir com um leitor de tela de verdade (Narrador ou NVDA). As setas das barras de rolagem são lidas em inglês, da biblioteca. 1.767 testes, 0 falhas, 28 pulados; Windows e Mac sem avisos.
