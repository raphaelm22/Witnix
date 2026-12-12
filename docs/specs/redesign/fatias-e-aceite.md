# Witnix repaginado: fatias de entrega (Atena, 2026-12-12)

Referência visual e de comportamento: `scratchpad\proto\project\Main.dc.html` (cenário "Proposto", lista à esquerda, 2 níveis). Os controles "Estilo", "Lista à" e "Linha" são do protótipo e **não** vão para o app.

## Decisões fechadas
Pastas virtuais (`folder` no `metadata.json` + `folders.json` na raiz) · lista à esquerda · gravação nova em "Sem pasta" · design system proposto · excluir vai para a Lixeira · visão Pastas com dois painéis ("Pastas" / "Sem pasta") e divisor arrastável · botão de lupa na barra que filtra só a lista (texto: título ou nome de pasta; participantes; tags), separado do Ctrl+K.

**Regra do filtro (assumida, confirmar):** dentro de participantes vale qualquer um; dentro de tags também (como no protótipo); entre texto, participantes e tags, todos.

## Regras para toda fatia
- Temas escuro e claro, pt-BR e en, janela 1240x800 e 960x600, tudo acionável por teclado.
- Nenhuma ação hoje disponível desaparece (Continuar, Localizar/Substituir, Desfazer/Refazer, Exportar, Copiar caminho, Abrir pasta, Reprocessar, notas expandidas, captura de tela).
- Nenhum arquivo de áudio ou pasta de gravação muda de lugar ou de nome ao organizar.
- Uma branch e um PR por fatia; cada onda termina numa tag beta para o usuário validar no app real (NativeAOT: testes em JIT não pegam tudo).
- Tamanho: P até 2 dias, M até 1 semana, G mais (estimativa sem medição).

## Onda 1: cara nova e base segura (sem mudar o formato dos dados)

**F1. Nome e tags postos durante a gravação não se perdem** (P)
Primeiro reproduzir: o problema foi visto só por leitura de código (`RecordingSession.StopAsync`).
1. Nome e tags dados durante a gravação continuam após o Stop.
2. O mesmo vale numa gravação continuada e durante a transcrição.
3. Há teste que falha antes da correção (ou que prova que o bug não existe; aí a fatia vira só o teste).

**F2. Design system novo** (M)
1. Cores, raios, avatares tingidos e botão Gravar sem brilho seguem o protótipo nos dois temas, inclusive Configurações e as janelas de aviso.
2. Texto e controles atendem contraste AA (4,5:1 no texto, 3:1 em ícones e bordas de foco).
3. Sem mudança de comportamento. Capturas antes e depois para o usuário aprovar.

**F3. Lista escaneável** (M)
1. Cada linha mostra título e, abaixo, quando, duração, avatares dos participantes e tags.
2. Estado aparece só na exceção (gravando, na fila, processando, sem texto), com texto; some o ponto verde.
3. Grupos de data recolhem; `Ctrl+B` e um botão recolhem a barra, e isso é lembrado.
4. Menu da linha tem Renomear (F2) e não tem Localizar, Desfazer e Refazer (seguem no "..." da gravação).
5. Com 500 gravações, a lista abre sem travar a janela (nomes de participantes em cache).

**F4. Leitura com cabeçalho compacto** (M)
1. Em 1240x800 a primeira fala começa acima de 35% da altura.
2. Barra de tempo de fala por pessoa, com percentuais que somam 100; clicar numa pessoa filtra as falas dela.
3. Ao rolar a conversa as vozes recolhem e o player continua visível; voltando ao topo reaparecem.
4. Horas escritas nas notas (mm:ss) são clicáveis e tocam naquele ponto.

**F5. Excluir para a Lixeira** (P/M)
1. A pasta inteira da gravação vai para a Lixeira; restaurada pelo Windows, reaparece completa (metadata, texto, áudio). Atenção: a exclusão atual apaga o metadata primeiro (`DiscardFolder`).
2. Se não houver Lixeira (unidade de rede, removível), o app avisa e só exclui definitivamente após confirmação explícita.
3. Arquivo preso: a gravação continua na lista e o erro aparece.
4. "Descartar" durante a gravação continua definitivo.

## Onda 2: organizar em pastas

**F6. Modo Pastas: ver, criar e mover** (G; depende de F1 e F3)
1. "Linha do tempo | Pastas" alterna por clique ou `Ctrl+1/2`, mantém a gravação selecionada e visível, e é lembrado; quem atualiza começa na Linha do tempo.
2. Painéis "Pastas" e "Sem pasta" com contagem, recolhíveis; divisor arrastável, ajustável pelo teclado, duplo clique volta a 50%, posição lembrada, nenhum painel aberto some (altura mínima).
3. Criar pasta na raiz e mover gravação por "Mover para..." (busca pasta ou cria e move), com aviso e Desfazer. O cabeçalho mostra a pasta e permite mover, inclusive a gravação em andamento.
4. Gravação nova (manual ou automática) cai em "Sem pasta"; "Continuar gravação" mantém a pasta; mover durante gravação ou transcrição sobrevive ao fim.
5. Apagado ou corrompido o `folders.json`, as pastas com gravações continuam aparecendo; nenhuma gravação some por valor inválido.

**F7. Gerir a árvore** (M; depende de F6)
1. Subpastas até 3 níveis; renomear na linha (F2) e mover pasta por menu, com Desfazer.
2. Nomes: não vazios, sem `/` e `\`, até 60 caracteres, únicos entre irmãs; o erro aparece na linha.
3. Não é possível mover uma pasta para dentro dela mesma nem passar de 3 níveis.
4. Apagar pasta nunca apaga gravação: o conteúdo sobe para a mãe, a confirmação diz quantas, e há Desfazer.
5. Falha no meio de um renomear (arquivo preso) é avisada e repetir conclui.

**F8. Arrastar e agir em lote** (M; depende de F6)
1. Arrastar gravações para pasta, para "Sem pasta" e pastas entre si, com destino válido realçado e inválido indicado.
2. Pasta fechada abre ao parar sobre ela; a lista rola ao arrastar perto da borda.
3. Seleção múltipla visível (caixa na linha, Ctrl e Shift) com barra "Mover, Tag, Excluir" e Esc para cancelar.
4. 10 gravações movidas em até 3 ações, com um único Desfazer.

**F9. Pastas na IA (MCP)** (P; depende de F6)
1. `list_recordings` e os detalhes mostram a pasta.
2. `list_recordings` filtra por `folder`, incluindo subpastas, ignorando maiúsculas e acentos.
3. A IA não cria, move nem apaga pastas.

## Onda 3: achar

**F10. Filtrar a lista (lupa)** (M; depende de F3; o texto por pasta depende de F6)
1. A lupa abre um painel com texto, participantes (com busca e contagem) e tags; a lista muda enquanto se escolhe, nos dois modos.
2. Texto casa título ou nome de pasta, sem diferenciar acento e maiúscula; participantes marcados: qualquer um.
3. Filtros ativos ficam visíveis como chips removíveis, com "N de M gravações", "Limpar" e estado vazio.
4. Não altera o Ctrl+K; o filtro não é lembrado ao reiniciar.
5. Substitui o bloco fixo de TAGS do rodapé (o bloco só sai quando esta fatia entrar).

**F11. Busca global completa (Ctrl+K)** (M)
1. Acha em títulos, falas, notas e tags; título vem primeiro.
2. Resultados agrupados por reunião, termo destacado, com pasta, data e duração; abrir uma fala vai até ela com destaque.
3. "Só em <pasta atual>" restringe ao conteúdo da pasta (após F6).
4. A busca inteligente (por sentido) continua funcionando.

**Ordem:** onda 1 = F1, depois F2; F3, F4 e F5 podem ser paralelas (F3 e F4 sobre F2). Onda 2 = F6, depois F7, F8, F9 (F7 e F8 mexem na mesma árvore: em sequência). Onda 3 = F10 e F11 em paralelo.
**Se precisar cortar:** horas clicáveis (F4.4), "Só em pasta" (F11.3), recolher grupos de data.

## Fora (desta repaginada)
Pastas reais em disco ou exportar a árvore; gravação em várias pastas; lista à direita ou opção de linha única; arquivar por série; paleta de comandos no Ctrl+K; filtro por período; filtros salvos e pastas inteligentes; fixar; waveform por falante; exportar Markdown; "Perguntar à IA"; tela Início; mini janela de gravação; LLM embutido, nuvem, calendário, temas customizáveis.

## Pontos a confirmar com o usuário
1. **Atalho do filtro.** O protótipo usa `Ctrl+F`, que no app já é Localizar/Substituir na conversa. Recomendo `Ctrl+Shift+F` para o filtro.
2. **Desfazer exclusão.** O protótipo mostra "Desfazer"; restaurar da Lixeira por código é trabalho extra e frágil. Recomendo confirmar antes, avisar "está na Lixeira" e não oferecer Desfazer na v1.
3. **"Qualquer um"** entre participantes (e entre tags).
4. **Largura padrão da barra:** 320 como no protótipo (hoje 280), mantendo a largura de quem já ajustou. Recomendo sim.

## Riscos
- Árvore com arraste e virtualização em Avalonia NativeAOT, e Lixeira via Shell (COM não roda no processo de UI AOT): Dédalo definir onde cada coisa roda antes de F5 e F6.
- TalkTrack preservar a chave `folder`: não verificado.
- Participantes sem nome ("Falante 2") não entram no filtro; quem não nomeia vozes verá a lista de participantes vazia (o painel precisa dizer por quê).
