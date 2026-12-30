# Painel Setup Gamer

O Painel Setup Gamer reúne os controles do setup na área de notificação do Windows. A tela inicial tem três opções: **LED**, **Monitor** e **Ar**. Em **LED** ficam a conexão, **Ligar**, **Desligar** e as seções **Cores e brilho**, **Estilo** e **Agendamento**, que controlam a fita OF10 por Bluetooth. Em **Monitor** ficam o brilho da tela e o HDR. **Ar** mostra por enquanto só como colocar o ar-condicionado Samsung no Wi-Fi; os controles ainda não existem. A seta ao lado do título volta à tela inicial. Abra **Painel Setup Gamer.cmd** e procure o ícone **Painel Setup Gamer** na seta **^** perto do relógio. Clique com o botão esquerdo para abrir o painel. Ao abrir uma seção, a anterior se fecha. Use **Ligar**, **Desligar**, as amostras de cor e o ajuste de **Brilho** de 0 a 100%. Para encerrar, clique com o botão direito no ícone e escolha **Sair**.

A primeira compilação requer o SDK .NET 8. O executável compilado usa o .NET Desktop Runtime 8. O painel oferece oito cores rápidas e um seletor de cores. A primeira ação localiza a fita. As seguintes reutilizam a conexão Bluetooth enquanto ela estiver disponível. Use Sair para liberar a conexão. Se a busca falhar, confira a alimentação e feche o Magic Lantern no iPhone.

Em **Estilo** ficam as animações gravadas no controlador, com os números e nomes da aba Style do Magic Lantern (o 1 do Básico é o **Auto Play**). Ao escolher um estilo, o monitor desenhado mostra uma prévia. Com a fita ligada, o estilo também toca nela; desligada, ele começa quando você clicar em **Ligar**. Ajuste a **Velocidade** e clique em **Salvar estilo** para guardá-lo no perfil do usuário do Windows. O estilo salvo volta selecionado quando o app abre. Escolher uma cor encerra o estilo atual. A prévia é uma aproximação feita a partir do nome de cada estilo, porque a fita não informa o que está tocando. No **Auto Play**, a fita segue a própria sequência e o desenho é só ilustrativo. Com uma cor escolhida, o desenho mostra essa cor.

A tela do monitor desenhado mostra **HDR** com uma chave ligada ou desligada, conforme o estado do HDR no Windows. A chave só indica o estado; para mudá-lo, use a opção **Monitor**. O indicador some quando a tela não oferece HDR.

O controle anterior pelo navegador continua disponível em **index.html**.

[Referência do perfil MELK-OF10](https://github.com/dave-code-ruiz/elkbledom/blob/main/custom_components/elkbledom/models.json)

[Referência dos códigos e nomes dos estilos](https://github.com/bombpersons/lotus-lamp-rs) (MIT)

### Automação no Windows

Execute **Ativar-Inicializacao.ps1** após compilar para registrar o widget no login do usuário atual. Quem já usava a versão chamada Painel do Monitor precisa executá-lo de novo, porque o nome do executável mudou; a entrada antiga é removida. No login ele apenas procura e conecta à OF10. Durante o encerramento normal da sessão, tenta apagar a fita antes que o Windows encerre o Bluetooth.

Em **Agendamento**, marque **Ligar a fita diariamente**, escolha o horário local e clique em **Salvar**. A programação começa desativada, com 18:00 como sugestão. Deixe o widget em execução no horário escolhido. O acionamento usa o estilo salvo no perfil ou, sem estilo salvo, a cor. O brilho salvo vale nos dois casos. Entrar no Windows depois do horário não dispara um acionamento atrasado.

Quando a conexão cai ou um comando falha, o widget descarta comandos pendentes e tenta reconectar. O primeiro comando de controle na recuperação é desligar a fita. Durante a perda de comunicação, a fita pode permanecer no estado anterior.

### Suspender, hibernar e sair

Ao suspender, hibernar, sair da conta, desligar ou reiniciar o Windows, o painel apaga a fita e libera a conexão. Quando alguém volta a usar o computador depois de suspender, hibernar ou sair da conta, o painel reconecta. Se a fita estava ligada, ela volta no mesmo estilo ou cor, mesmo que o estilo não esteja salvo; se estava desligada, continua apagada. Depois de desligar ou reiniciar o Windows, use **Ligar**. Só é possível apagar a fita se ela estiver conectada nesse momento. Se ela foi liberada antes com **Desconectar**, o painel não envia nada e não reconecta sozinho ao acordar.

### Troca de usuário

Ao usar **Trocar usuário** no Windows, o painel da conta que sai cancela os comandos pendentes, interrompe a reconexão e libera a fita. Ao voltar, a conta ativa tenta conectar novamente. A troca de conta, por si só, não envia comandos de ligar ou desligar.
A seleção pendente é gravada ao sair da sessão. Quando a conta volta a assumir a fita, o painel reaplica o estilo ativo dessa conta ou, sem estilo, a cor. O brilho salvo vale nos dois casos.
