# Witnix, repaginada: plano técnico (Dédalo, 2026-12-12)

Base: código em `main` (13682eb), brief da Atena, protótipo `proto/project/Main.dc.html`, `docs/arquitetura/README.md`. Nada foi compilado nem executado; o que é hipótese está marcado.

## 0. Achados no código que mudam o plano

| # | Achado | Evidência | Efeito |
|---|---|---|---|
| A1 | Nome e tags postos durante a gravação se perdem no Stop. A sessão guarda o metadata do início e o regrava. `NameAfterMeeting` relê depois, vê `name` vazio e põe o nome da reunião por cima. Confirmado por leitura, não reproduzido | `RecordingSession.StopAsync` (`WriteMetadata(metadata)`), `HostCore.Rename/SetTags` | Bug atual. A pasta teria o mesmo. Corrigir antes |
| A2 | Todo `StateChanged` (inclusive progresso de job) relê o `metadata.json` de todas as gravações na thread da UI | `MainViewModel.UpdateQueueStatus` chama `r.Refresh()` | Com 500 gravações, ameaça o critério de 200 ms |
| A3 | Leitura que falha (arquivo preso) vira "gravação apagada": a linha some | `JsonFile.TryRead` devolve null; `OnRecordingChanged` remove o item | Piora com escritas em lote (renomear pasta) |
| A4 | O MCP `get_recording` já imprime `folder:` com o caminho no disco | `RecordingLibrary.Details` | Renomear para `directory:`; `folder:` passa a ser a pasta virtual |
| A5 | `Ctrl+F` hoje é "localizar na gravação"; no protótipo é "Filtrar lista" | `MainWindow.OnKeyDown`; protótipo `onKey` | Decidir (seção 4) |
| A6 | O protótipo mostra "Desfazer" depois de mandar para a Lixeira | `trash()` no protótipo | Restaurar da Lixeira é trabalho à parte (D5) |

**TalkTrack (risco aberto do brief):** no repositório público (`ObscureAintSecure/TalkTrack`, HEAD), o renomear relê o `metadata.json`, altera `name` e regrava o dicionário inteiro (`app/main_window.py`, ~1579-1586). Chaves desconhecidas, como `folder`, sobrevivem. A instalação local do usuário não foi conferida. Atenção: ele adota como "Recovered" qualquer **diretório** sem metadata na raiz; não criar diretórios novos ali (`folders.json`, um arquivo, é ignorado).

## 1. Decisões

### D1. Modelo de dados das pastas
- **Recomendo:** `"folder": "Clientes/Acme"` no `metadata.json` (ausente = Sem pasta) é a verdade de onde cada gravação mora. `folders.json` na raiz das gravações (`{"version":1,"folders":[...]}`) só registra as pastas existentes, inclusive vazias. Sem campo de ordem (R4 é alfabético). A árvore é a união dos dois.
- **Tipo no Core:** `FolderPath` (1 a 3 segmentos, sem vazio, sem `/` `\`, até 60 caracteres, igualdade sem maiúsculas), criado por um único parser na borda (metadata, folders.json, IPC, MCP). Valor inválido é normalizado (excesso de níveis é cortado), nunca esconde a gravação.
- **Renomear/mover pasta não é atômico.** Ordem: (1) acrescentar o caminho novo no `folders.json`; (2) reescrever os metadata; (3) tirar o antigo só se todos deram certo. Repetir a operação completa o que faltou.
- **Descartada:** mapa central `id -> pasta` no `folders.json`. É mais simples (renomear = 1 escrita atômica, sem tocar em metadata), mas um arquivo corrompido ou em conflito de sincronização perde a organização inteira, e a gravação copiada para outro lugar perde a pasta. Se o spike ou o uso mostrarem renomeações parciais frequentes, é a alternativa a reconsiderar.
- **Reversibilidade:** baixa depois de publicado (formato em disco). Vale um ADR.

```mermaid
flowchart LR
  UI[App: comandos] -->|IPC| H
  subgraph H[Host, único escritor]
    RS[RecordingStore<br/>um lock, ler-alterar-gravar]
  end
  SES[Sessão / Job / Recuperação] --> RS
  RS --> M[(metadata.json)]
  RS --> F[(folders.json)]
  M -.leitura.-> LIB[App: biblioteca em memória]
  F -.leitura.-> LIB
  M -.leitura.-> MCP[MCP]
```

### D2. Concorrência sobre metadata.json (App, Host, TalkTrack)
- **Recomendo:** um `RecordingStore.Update(dir, meta => ...)` no Host, com um lock único, relendo do disco antes de gravar. Todos os escritores passam por ele: Rename, SetTags, SetFolder, NameAfterMeeting, Stop, BeginPart, FinishPart, RecoverPart, fim de job (`TranscribeFrom`). A sessão deixa de ser dona do nó inteiro: no Stop aplica só o que é dela (`stopped_at`, `duration`, `audio_files`, `parts`, `recovered`).
- O lock também elimina a colisão no `metadata.json.tmp` compartilhado.
- **Leitores:** abrir com `FileShare.ReadWrite | Delete` e o escritor repetir o `Move` algumas vezes (hoje um leitor pode fazer a troca falhar; hipótese a cobrir com teste). "Não consegui ler" passa a ser diferente de "não existe" (A3).
- **App e MCP continuam só lendo.** App e TalkTrack não rodam juntos (premissa já registrada na arquitetura): sem lock entre processos.
- **Descartadas:** lock de arquivo entre processos (o TalkTrack não o respeitaria); arquivo separado só para os dados do Witnix (resolve a concorrência, mas divide nome e tags em duas fontes).

### D3. Árvore e arraste no Avalonia 12 com NativeAOT
- **Recomendo:** `ListBox` com a árvore achatada em linhas (`ListEntry` ganha `FolderRow` com profundidade e aberto/fechado). É o padrão que o app já usa e o protótipo também. O `ListBox` virtualiza por padrão.
- Dois painéis ("Pastas" e "Sem pasta") = dois ListBox num Grid com `GridSplitter` em linhas `*`; proporção e painéis fechados em `UiSettings`.
- **Seleção múltipla tem um dono só:** um estado no ViewModel (diretórios marcados, âncora, aberta). Os dois ListBox refletem. `SelectedItems` de duas listas independentes vai brigar.
- **Arraste:** `DragDrop` do Avalonia com formato só do processo. **Plano B** (se o spike falhar): arraste próprio com captura do ponteiro, só dentro da janela, mais fácil de testar em headless.
- **Descartadas:** `TreeView` (não virtualiza, e a multi-seleção e o arraste continuam por fazer); `TreeDataGrid` (dependência nova, com licenciamento a conferir).
- **Custo aceito:** setas esquerda/direita, F2 e leitura por leitor de tela como árvore são nossos.

### D4. Cache de participantes e biblioteca
- **Recomendo:** cache **só em memória** por gravação (metadata + `speaker_names.json`), invalidado pelo `RecordingChanged` do Host e pela data do arquivo na recarga. Carga inicial fora da thread da UI. Mudança de estado do Host atualiza só o selo, sem reler disco (A2).
- Participantes da lista e do filtro = **nomes dados** em `speaker_names.json` (arquivo pequeno). Falantes sem nome não entram. Tempo de fala é calculado só na gravação aberta, a partir do transcript.
- **Descartado:** índice persistido (mais um arquivo para invalidar e mais um escritor). Reconsiderar se a medição com 500 gravações em pasta sincronizada passar do aceitável.

### D5. Lixeira
- **Recomendo:** no Host, `IFileOperation` (interop gerado) movendo a **pasta inteira**, sem apagar o metadata antes. Um sink recusa a operação quando o Windows apagaria de vez (rede, unidade sem Lixeira, item maior que a cota; gravações são grandes). Nesse caso o app pergunta "Excluir definitivamente?".
- **Descartadas:** `SHFileOperation` com `FOF_ALLOWUNDO` (pode apagar de vez sem avisar, ou abrir diálogo atrás da janela); `Microsoft.VisualBasic.FileSystem` (traz o runtime de desktop, que o build evita).
- **Desfazer exclusão:** não na v1. O aviso diz "Enviada para a Lixeira do Windows". O sink recebe o item criado na Lixeira, então dá para acrescentar depois.
- **Restaurar pelo Explorer:** o app não observa o disco; recarregar a lista ao reativar a janela.
- **Descartar gravação em andamento** e gravação curta demais continuam exclusão direta.

### D6. Tema e tokens
- **Recomendo:** trocar os **valores** em `App.axaml` mantendo as **chaves**; raio 12 -> 10; novos pincéis de avatar tingido (um por falante); atualizar `FluentTheme.Palettes`. O enum `ThemeChoice` e o valor salvo não mudam. Teste automático de contraste AA sobre os recursos.
- **Descartada:** terceiro tema convivendo com os atuais (brief: sem temas novos).
- **Lembrar:** screenshots de `docs/`, da loja e do site ficam desatualizados.

### D7. Operações, desfazer e IPC
- Cada operação de pasta devolve um `FolderChange` (pasta anterior de cada gravação + lista anterior); uma única chamada o restaura. Cobre Desfazer de mover, renomear, mesclar e apagar.
- Excluir pasta nunca chama exclusão de gravação (caminhos de código separados).
- `Ipc.ContractVersion` 13 -> 14 (sobe no primeiro PR que mudar o contrato de cada release). Tudo vai no mesmo pacote.

## 2. Riscos e spikes

| Risco | Prob./impacto | Tratamento |
|---|---|---|
| Arraste OLE falha no NativeAOT (o app já teve queda por COM em UI Automation) | média / alto | **SP1** |
| Pressionar item já selecionado desfaz a multi-seleção antes de arrastar | alta / médio | **SP1** |
| Lixeira: apagar de vez sem aviso, pasta presa (player, OneDrive), movimento parcial | média / alto (perda de áudio) | **SP2** |
| `MainWindow.axaml` (1360 linhas) vira gargalo de conflito | alta / médio | item 03 primeiro |
| 500 gravações acima de 200 ms | média / médio | item 02 + medição |
| 1a fala acima de 35% em 1240x800 | baixa / médio | teste headless no item 07 |
| Sincronização prende metadata no meio de renomear pasta | média / médio | operação repetível + aviso do que ficou |
| Escopo do protótipo maior que o brief (ações em lote, horas clicáveis, tempo de fala, trilho) | alta / médio | itens 15 e 16 são cortáveis |

**Antes de tudo (descartáveis, sem PR):**
- **SP1 (P/M), publicado com `PublishAot=true`:** dois ListBox, seleção compartilhada, arrastar várias linhas, expandir ao pairar, rolar na borda, soltar inválido, 500 linhas alternando o modo. Saída: DragDrop ou plano B.
- **SP2 (P):** `IFileOperation` no Host com sink, em disco local, OneDrive, pendrive/rede, arquivo aberto, pasta acima da cota.

Os itens 01 a 04 não dependem dos spikes.

## 3. Itens (cada um ~1 PR)

Tamanho: P até 2 dias, M até 1 semana, G mais (mesma régua do brief, sem medição). Todo item leva testes e textos pt-BR/en.

| # | Item (fatia) | Entrega e toque principal | Depende | Tam. | Onda |
|---|---|---|---|---|---|
| 01 | Escrita segura do metadata | `RecordingStore`, corrige A1 e A3. Host, Core | - | M | 1 |
| 02 | Biblioteca em memória | carga fora da UI, sem releitura por estado, medição com 500. `MainViewModel`, `RecordingItem` | - | M | 1 |
| 03 | Separar a janela | `SidebarView` e `RecordingHeaderView`, sem mudança visual. XAML e code-behind | - | P | 1 |
| 04 | Design system grafite/violeta | tokens, avatares, raio, teste de contraste | - | P | 1 |
| 05 | Excluir pela Lixeira | D5 + confirmação nova. Host, contrato | SP2 | M | 1 |
| 06 | Lista em duas linhas | hora, duração, avatares, tags; estado só na exceção; grupos recolhíveis | 02, 03, 04 | M | 2 |
| 07 | Cabeçalho compacto e player | tempo de fala, filtrar por voz, ±15 s; 1a fala até 35% | 03, 04 | M | 2 |
| 08 | Pastas: atribuir | `FolderPath`, `folders.json`, "Mover para..." (com criar pasta), caminho no cabeçalho, Desfazer. Utilizável sem a árvore | 01, 02 | M | 2 |
| 09 | Visão Pastas | alternador, `Ctrl+1/2`, dois painéis, divisor, estado salvo, revelar a selecionada | 06, 08, SP1 | G | 3 |
| 10 | MCP com pastas | `folder` em listar e detalhes, filtro com subpastas, `directory:` (A4) | 08 | P | 3 |
| 11 | Busca global | títulos, notas, tags; agrupada, destaque, pasta, "só em" | 02, 08 | M | 3 |
| 12 | Gerir pastas | nova/subpasta, F2 na linha, mover pasta, mesclar, apagar (conteúdo sobe), limites | 09 | M | 4 |
| 13 | Filtrar lista (lupa) | painel com título/pasta, participantes (OU), tags (OU), chips; vale nos dois modos | 02, 06, 09 | M | 4 |
| 14 | Arrastar e soltar | gravações e pastas, destino válido/inválido, expandir ao pairar | 09, 12, SP1 | M | 5 |
| 15 | Lote e menus | barra Mover/Tag/Excluir, caixas de marcação, menu da linha refeito (Renomear, Mover; sem Desfazer/Refazer) | 05, 06, 08 | P/M | 4 |
| 16 | Acabamento | trilho `Ctrl+B`, horas clicáveis nas notas, 960x600, screenshots e docs | 09, 07 | M | 5 |

**Paralelismo**
- Onda 1: 01, 02, 04, 05 em paralelo; 03 entra primeiro na parte de UI (01 e 05 tocam `HostCore`, em trechos diferentes).
- Onda 2: 06, 07, 08 em paralelo (07 e 08 se encontram no cabeçalho: 08 só acrescenta a linha da pasta).
- Onda 3: 09, 10, 11 em paralelo.
- Onda 4: 12, 13, 15 (os três tocam a barra lateral: integrar em sequência 15, 12, 13).
- Onda 5: 14 e 16.

**Cortes possíveis:** 16, depois tempo de fala/filtro por voz do 07, depois 14 (o "Mover para..." já cobre mover).
**Releases sugeridos (canal beta):** após ondas 1-2 (visual + atribuir pasta); após onda 4 (pastas completas).
**Documentação:** ADRs novos para D1 e D2 (estende o ADR-04: Host único escritor, agora também com um único ponto de escrita).

## 4. Para o usuário decidir

1. **`Ctrl+F`:** recomendo valer pelo foco (na barra lateral filtra a lista; na conversa localiza na gravação). O protótipo usa sempre para filtrar.
2. **Desfazer exclusão:** recomendo não na v1 (restaurar pela Lixeira).
3. **Sem Lixeira disponível:** recomendo perguntar antes de excluir definitivamente.

## SP2: resultado do spike da Lixeira (2026-12-12)
- `IFileOperation` move a pasta inteira como um item, íntegra e restaurável (acentos, caminho longo). Arquivo aberto: nada muda,
  repetir depois funciona (soltar o player antes).
- O sink recusa quando falta `TSF_DELETE_RECYCLE_IF_POSSIBLE` (0x80) (testado em UNC), mas **não detecta item acima da cota**.
- Item 6: STA, `[GeneratedComInterface]`, sucesso = HRESULT de PostDelete/Perform e pasta sumida; antes de chamar, somar o tamanho
  e comparar com `BitBucket\Volume\{guid}` (`MaxCapacity`, `NukeOnDelete`); acima ou sem chave, perguntar "Excluir definitivamente?".
- Não testado: NativeAOT, OneDrive, pendrive, rede real, `NukeOnDelete=1`, apagar de fato acima da cota, Lixeira cheia.

## SP1: resultado do spike de arraste (2026-12-12): usar o `DragDrop` do Avalonia
Publicado em NativeAOT; o usuário testou à mão (várias linhas para uma pasta, abrir ao pairar, rolar na borda, soltar inválido
e Esc): os quatro funcionaram. Para os itens 11 e 17: `[STAThread]` (o app já tem); tratar o press em Tunnel com `Handled=true`
e reduzir a seleção só no release; decidir se recolher uma pasta desmarca as linhas escondidas (senão são arrastadas junto).
