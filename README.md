# Painel do Monitor

O Painel do Monitor reúne os controles do monitor na área de notificação do Windows. A seção **Iluminação RGB** controla a fita OF10 por Bluetooth. Abra **Painel do Monitor.cmd** e procure o ícone **Painel do Monitor** na seta **^** perto do relógio. Clique com o botão esquerdo para abrir o painel. Use **Ligar**, **Desligar**, as amostras de cor e o ajuste de **Brilho** de 0 a 100%. Para encerrar, clique com o botão direito no ícone e escolha **Sair**.

A primeira compilação requer o SDK .NET 8. O executável compilado usa o .NET Desktop Runtime 8. O painel oferece oito cores rápidas e um seletor de cores. A primeira ação localiza a fita. As seguintes reutilizam a conexão Bluetooth enquanto ela estiver disponível. Use Sair para liberar a conexão. Se a busca falhar, confira a alimentação e feche o Magic Lantern no iPhone.

O controle anterior pelo navegador continua disponível em **index.html**.

[Referência do perfil MELK-OF10](https://github.com/dave-code-ruiz/elkbledom/blob/main/custom_components/elkbledom/models.json)

### Automação no Windows

Execute **Ativar-Inicializacao.ps1** após compilar para registrar o widget no login do usuário atual. No login ele apenas procura e conecta à OF10. Durante o encerramento normal da sessão, tenta apagar a fita antes que o Windows encerre o Bluetooth.

Em **Agendamento**, marque **Ligar a fita diariamente**, escolha o horário local e clique em **Salvar**. A programação começa desativada, com 18:00 como sugestão. Deixe o widget em execução no horário escolhido. O acionamento usa a cor e o brilho salvos no perfil. Entrar no Windows depois do horário não dispara um acionamento atrasado.

Quando a conexão cai ou um comando falha, o widget descarta comandos pendentes e tenta reconectar. O primeiro comando de controle na recuperação é desligar a fita. Durante a perda de comunicação, a fita pode permanecer no estado anterior.
