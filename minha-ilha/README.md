# Minha Ilha

Uma "ilha dinâmica" para o Windows: uma pílula no topo da tela que mostra o que está tocando
e se abre quando você passa o mouse.

## O que ela faz

- Entalhe preto e fino (20 px) colado no topo da tela, com "ombros" curvos, quando nada está acontecendo.
- Música tocando: o entalhe mostra barrinhas de som. Com o microfone mudo, um ícone vermelho aparece dentro dele.
- Passe o mouse: abre o painel com o player (nome, artista, tempo, anterior / pausar / próxima) e a estante.
  Na linha dos controles: 🎧 saída de áudio (à esquerda), 🎤 microfone e 🔊 volume (à direita).
  Fecha assim que o mouse sai. Um clique deixa aberta; outro clique volta ao normal.
- **Estante de arquivos:** arraste arquivos ou pastas para a ilha e arraste de volta para qualquer pasta ou programa.
  Clique duas vezes num item para abrir; o "x" tira da estante. A estante guarda só o caminho: nada é copiado.
- **Print na estante:** tire um print (Win+Shift+S ou PrtScn), aparece "Print salvo" por 4 segundos e o print
  fica na estante. Ele sai da estante quando você arrasta para algum lugar, ou depois de 12 horas.
- **Volume:** clique no 🔊 e a linha do tempo vira uma barra de volume (clique ou arraste). Também dá para
  usar a rodinha do mouse em cima do 🔊. É o volume geral do Windows.
- **Saída de áudio:** no painel aberto, clique no ícone 🎧 (o nome aparece ao passar o mouse) e escolha outra.
  Quando a saída muda (pela ilha ou ao conectar um fone), aparece um aviso rápido com o nome dela.
- **Microfone:** um clique no ícone 🎤 muta/desmuta o microfone no Windows (vale para todos os programas).
  Enquanto estiver mudo, o entalhe mostra "Mudo" em vermelho, ou um ícone vermelho dentro dele se estiver
  mostrando outra coisa (música ou alerta). Obs.: Discord/Teams/Meet não ficam sabendo do mudo
  do Windows, então o botão deles continua parecendo "ligado".
- **Alerta de uso alto:** CPU acima de 90% por 10 segundos, ou memória acima de 95% por 30 segundos,
  mostra "⚠ CPU 94%" no entalhe por 10 segundos e some. Passe o mouse para abrir o Gerenciador de Tarefas,
  dispensar o alerta ou ir para o player e a estante. Um novo alerta do mesmo tipo só aparece depois que o
  uso baixar e subir de novo. O uso atual aparece no canto do painel aberto, ao lado de "ESTANTE".
- Some por completo em tela cheia (jogos, filmes, vídeo em tela cheia) e volta ao sair.
- Ícone perto do relógio (botão direito): **Iniciar com o Windows** e **Sair**.

Funciona com qualquer app que aparece no controle de mídia do Windows: Spotify, YouTube no navegador, VLC etc.

## Como baixar e abrir

1. Abra a aba **Actions** deste repositório no GitHub.
2. Clique na execução mais recente de **Minha Ilha - gerar .exe** (com o ✓ verde).
3. Lá embaixo, em **Artifacts**, baixe **MinhaIlha** (vem em .zip).
4. Extraia o `MinhaIlha.exe` para a pasta que quiser (por exemplo, `Documentos\Minha Ilha`) e clique duas vezes.
5. Se aparecer "O Windows protegeu o seu computador": **Mais informações → Executar assim mesmo**.
   Isso acontece com qualquer programa sem assinatura digital paga.

Não precisa instalar nada: o .exe já leva tudo o que precisa.

## Se algo der errado

Os erros ficam anotados em `%LOCALAPPDATA%\MinhaIlha\erros.log`.
