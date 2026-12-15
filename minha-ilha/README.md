# Minha Ilha

Uma "ilha dinâmica" para o Windows: uma pílula no topo da tela que mostra o que está tocando
e se abre quando você passa o mouse.

## O que ela faz (etapas 1 e 2)

- Pílula preta no topo da tela quando nada está acontecendo.
- Música tocando: a pílula mostra barrinhas de som.
- Passe o mouse: abre o painel com o player (capa, nome, tempo, anterior / pausar / próxima) e a estante.
  Fecha assim que o mouse sai. Um clique deixa aberta; outro clique volta ao normal.
- **Estante de arquivos:** arraste arquivos ou pastas para a ilha e arraste de volta para qualquer pasta ou programa.
  Clique duas vezes num item para abrir; o "x" tira da estante. A estante guarda só o caminho: nada é copiado.
- **Print na estante:** tire um print (Win+Shift+S ou PrtScn), aparece "Print salvo" por 4 segundos e o print
  fica na estante. Ele sai da estante quando você arrasta para algum lugar, ou depois de 12 horas.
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

## Próximas etapas

3. Trocar a saída de áudio e mutar o microfone
4. Alerta de uso alto (CPU/RAM)
5. Ajustes finais
