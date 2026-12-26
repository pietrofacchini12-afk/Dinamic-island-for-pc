# Mais funções, com liga e desliga (26/12/2026, terceira versão do dia)

- **Ajustes** (aba Sistema, botão Ajustes): liga e desliga cada função e cada aba. O que está desligado não ocupa espaço.
- **Notificações do Windows** na ilha fechada, com o ícone do app. Clique para abrir o app.
- **Agenda**: lembretes escritos do seu jeito ("amanhã 9h dentista", "em 20 min forno"), notas que se salvam sozinhas e o
  seu calendário, colando o link iCal em Ajustes. O próximo compromisso aparece na ilha uma hora antes.
- **Microfone e câmera em uso**: bolinha laranja e verde. Passe o mouse para ver qual app.
- **Segue o mouse** entre monitores, mantendo a mesma posição.
- **Ações rápidas**: print, tema claro ou escuro, bloquear e suspender.
- **Letra da música** sincronizada, desligada de fábrica. Ligada, envia o nome da música e do artista ao site lrclib.net.
- **Tocar música com um clique**: com Spotify Premium conectado em Ajustes, clicar numa música da busca (ou Enter) já a
  toca, sem o Spotify vir para a frente. Sem Premium ou sem conectar, a busca abre o Spotify como antes.
- **Notificações refeitas**: cartão com ícone, título e até três linhas da mensagem. Quando chegam várias, formam fila sem repetir. Com
  o mouse em cima, o cartão espera. O X dispensa. As do celular só aparecem se você ligar em Ajustes.
- **Sem barulho**: timer e lembretes avisam só na tela. O som é opcional, em Ajustes.
- **Seguir o mouse**: troca de monitor mais rápido, sem piscar no tamanho errado e sempre por cima das outras janelas.
- **Corrigido**: a ilha ficava atrás de uma janela que também estivesse marcada como "sempre no topo". Agora volta sozinha.
- Timer e lembretes agora avisam também com a ilha aberta.
- **Consumo menor**: sem música, cerca de 2% de um núcleo do processador. Com música, a animação gasta bem menos que antes.

---

# Funções novas (26/12/2026, segunda versão do dia)

- **Bandeja de arquivos** (aba Arquivos): solte arquivos ou pastas na ilha, mesmo fechada, e arraste depois para outro app
  ou pasta, um por vez ou todos juntos. A bandeja guarda só o caminho: os arquivos não saem do lugar. O conversor agora
  fica aqui, e o arquivo convertido já entra na bandeja.
- **Copiados**: os últimos 30 textos, links, imagens e arquivos copiados. Um clique copia de novo. Fica só na memória,
  ignora cópias que gerenciadores de senha marcam como privadas e dá para desligar.
- **Timer**: clique no relógio. Foco de 25 min, pausa de 5 min ou o tempo que quiser. A contagem aparece na ilha fechada.
- **Avisos** na ilha fechada: tomada, bateria fraca (20, 10 e 5%) e Bluetooth conectado ou desconectado.
- **Some em tela cheia**: sai da frente de jogos e vídeos no mesmo monitor. Ctrl+Alt+Espaço ainda abre a ilha.
- Avisos e tela cheia têm chave na aba Sistema.

---

# Versão nova (26/12/2026)

## Design
- Visual refeito: preto limpo, ícones do Windows, compacto (34 px de altura fechada, 520 px de largura aberta).
- O X e o botão de recolher têm espaço próprio e não ficam mais em cima das abas.
- Sumiu o "quadrado invisível" atrás da ilha. Cliques em volta dela passam para o que está atrás.
- A cor de destaque acompanha a capa do álbum.
- Ícone próprio para o app.

## Corrigido
- **Volume**: ainda não funcionava na versão de 18/12, apesar do que está escrito abaixo. Um identificador do
  Windows estava errado. Agora muda o volume de verdade, com botão de mudo.
- **Gravação de tela**: antes só abria a Ferramenta de Captura. Agora o próprio app grava o monitor em MP4
  (sem som), em `Vídeos\Dynamic Island`.
- **Fechar o app não abre mais nenhum gravador**. Se estiver gravando, ele termina de salvar o vídeo antes.
- **IA**: guarda o contexto da conversa. O serviço gratuito limita a cerca de uma resposta a cada 45 s; o app espera
  e tenta de novo sozinho. Contas são resolvidas na hora, sem internet.
- **Busca**: encontra também apps da Microsoft Store e ignora acentos.
- **Cantos e bordas**: a ilha abre para o lado que tem espaço e fica inteira dentro do monitor. Funciona com
  monitores em escalas diferentes.
- Clima, memória e bateria mostram só dados reais. Os valores inventados de GPU e Wi-Fi foram removidos.

## Novo
- Arrastar um arquivo até a ilha para converter.
- Clicar na barra da música para ir a um ponto dela.
- Remover um atalho com o botão direito ou com a tecla Delete.
- Botão de copiar na janela de tradução.
- Pasta `Testes`: `dotnet run --project Testes/Testes.csproj`.

---

# Correções e melhorias (18/12/2026)

O código original está guardado em `_backup_original/` (fica fora da compilação).
Um executável já compilado com as correções está em `DynamicIsland_corrigido/DynamicIsland.exe`
(precisa do .NET 6 Desktop Runtime, o mesmo que o app já usava).

## Bugs graves corrigidos
- **Configurações apagadas a cada inicialização**: o `CheckBox` "Iniciar com o Windows" disparava o evento
  `Checked` durante o carregamento da janela, antes das configurações serem lidas, e salvava as configurações
  padrão por cima das suas (posição da ilha, cidade do clima, apps rápidos adicionados).
- **Controle de volume nunca funcionava**: as interfaces COM de áudio estavam com GUIDs errados e sem `[ComImport]`,
  então o cast falhava e o slider ficava sempre em 0%. Agora também acompanha a troca de dispositivo de saída
  (fone ↔ caixa de som).
- **Fechar o app iniciava uma gravação do Game Bar**: ao fechar, o app sempre enviava Win+Alt+R.
  Agora só envia se foi o próprio app que iniciou uma gravação pelo Game Bar.
- **Segurança**: o assistente de IA aceitava qualquer certificado TLS (qualquer pessoa na rede podia ler/alterar
  as conversas). Removido.
- **Duplo clique em campos de texto/resultados recolhia a ilha** (ex.: selecionar uma palavra, abrir um arquivo
  na busca). Agora o duplo clique só alterna a ilha fora dos controles.
- **Marquee (texto rolando) registrado duas vezes**, rolando com o dobro da velocidade.
- **Conversor de PDF gerava arquivos corrompidos** com acentos (offsets e `/Length` errados) e não extraía texto
  de praticamente nenhum PDF real (não descompactava os streams). Reescrito.
- **DOCX → texto** enchia o texto de linhas em branco; DOCX gerado podia ficar corrompido com caracteres de controle.

## Outras correções
- Barra de progresso da música agora anda em tempo real (antes ficava parada entre atualizações).
- Respostas antigas não sobrescrevem mais as novas (busca de músicas e informações de mídia).
- Capa do álbum: a cor dominante agora usa a imagem inteira (antes usava só um canto de 16×16 px) e prioriza
  cores vivas.
- Tradutor de tela: Esc ou botão direito cancela a seleção; a seleção cobre exatamente a tela principal;
  a sobreposição não aparece mais na captura; OCR amplia seleções pequenas; quebras de linha preservadas;
  o tradutor reserva (MyMemory) agora é usado de fato quando o Google falha.
- Calculadora da IA: "1.000 + 1" agora dá 1.001 (antes dava 2); divisão por zero dá uma mensagem amigável.
- Busca de arquivos: inclui atalhos do Menu Iniciar (apps), é atualizada a cada 10 minutos, indexação muito
  mais rápida e resultados ordenados por relevância.
- Clima: sem conexão mostra "Sem conexão" em vez de um clima inventado; localização em cache
  (evita bloqueio das APIs gratuitas); mais códigos de tempo (garoa, chuva congelante, neve).
- Conversor: imagem → PDF, transparência de PNG vira branco (não preto) em JPG/BMP, arquivos de texto em
  ANSI/Windows-1252 não ficam com acentos quebrados, arquivo parcial é apagado em caso de erro.
- Gravação de tela: estado não fica mais "gravando" de forma inconsistente.
- Posição salva fora da tela (monitor desconectado) volta para o centro da tela principal.
- Configurações salvas de forma atômica (não corrompem se o PC desligar no meio).
- Apenas uma instância do app por vez; exceções não derrubam mais o app (registradas em
  `%AppData%\DynamicIsland\error.log`).
- Não registra `dotnet.exe` como programa de inicialização quando rodado com `dotnet run`.
- Botões de IA/tradução/conversão não disparam duas vezes com cliques repetidos.

## Novos recursos
- **Atalho global Ctrl+Alt+Espaço**: abre/fecha a ilha de qualquer lugar e já coloca o cursor no campo de
  texto da aba aberta (IA ou busca). Se outro programa já usa esse atalho, ele simplesmente não é registrado.
- **Volume pela rodinha do mouse**: role a rodinha sobre a ilha para subir/baixar o volume (2% por passo).
  Com a ilha recolhida, o volume aparece por um instante no lugar do nome da música.
- **Teclado**: Esc recolhe a ilha; com a ilha aberta, Ctrl+← / Ctrl+→ voltam/avançam a música e Ctrl+P
  pausa/toca.
- **Busca**: Enter abre o primeiro resultado; setas ↑/↓ escolhem outro resultado e Enter abre.
- **Apps rápidos**: clique com o botão direito em um app para removê-lo da lista.
- **Bateria**: mostra ⚡ quando está carregando e fica amarela abaixo de 20% e vermelha abaixo de 10%.
