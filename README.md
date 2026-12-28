# Luz do monitor

Controle local para ligar e desligar a fita OF10 pelo Bluetooth do Windows. Abra **Luz do monitor.cmd**, clique em **Conectar fita** e selecione OF10 ou MELK-OF10. Use **Ligar** ou **Desligar**. Se a fita estiver ocupada, feche o Magic Lantern no iPhone e repita a busca.

A janela usa o Chrome ou o Edge e a API Web Bluetooth. O aplicativo envia os comandos pelo serviço FFF0, característica FFF3. A interface confirma o envio do comando. Confira a resposta física na fita.

[Referência do perfil MELK-OF10](https://github.com/dave-code-ruiz/elkbledom/blob/main/custom_components/elkbledom/models.json)
