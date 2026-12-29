# Painel do Monitor

O Painel do Monitor reúne os controles do monitor na área de notificação do Windows. A seção **Iluminação RGB** controla a fita OF10 por Bluetooth. Abra **Painel do Monitor.cmd** e procure o ícone **Painel do Monitor** na seta **^** perto do relógio. Clique com o botão esquerdo para abrir o painel. Use **Ligar**, **Desligar**, as amostras de cor e o ajuste de **Brilho** de 0 a 100%. Para encerrar, clique com o botão direito no ícone e escolha **Sair**.

A primeira compilação requer o SDK .NET 8. O executável compilado usa o .NET Desktop Runtime 8. O painel oferece oito cores rápidas e um seletor de cores. A primeira ação localiza a fita. As seguintes reutilizam a conexão Bluetooth enquanto ela estiver disponível. Use Sair para liberar a conexão. Se a busca falhar, confira a alimentação e feche o Magic Lantern no iPhone.

O controle anterior pelo navegador continua disponível em **index.html**.

[Referência do perfil MELK-OF10](https://github.com/dave-code-ruiz/elkbledom/blob/main/custom_components/elkbledom/models.json)

### Automação no Windows

Execute **Ativar-Inicializacao.ps1** após compilar para registrar o widget no login do usuário atual. Ao entrar no Windows ele procura a OF10 em segundo plano e tenta novamente se o Bluetooth ainda estiver inicializando. A partir das 18h no horário local da entrada, envia também o comando de ligar. Antes disso, apenas conecta. Durante o encerramento normal da sessão, o widget em execução tenta apagar a fita antes que o Windows encerre o Bluetooth.
A cor e o brilho selecionados ficam salvos no perfil do Windows. Ao ligar automaticamente a partir das 18h, o widget reaplica os dois ajustes. Até a primeira seleção, a fita mantém os ajustes próprios.
