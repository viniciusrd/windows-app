const connect = document.querySelector('#connect');
const on = document.querySelector('#on');
const off = document.querySelector('#off');
const statusText = document.querySelector('#status');
let device;
let channel;
let busy = false;
let initialized = false;

function update(message) {
  statusText.textContent = message;
  connect.textContent = channel ? 'Desconectar fita' : 'Conectar fita';
  connect.disabled = busy || !navigator.bluetooth;
  on.disabled = off.disabled = busy || !channel;
}

function disconnected() {
  channel = null;
  initialized = false;
  update('Fita desconectada. Conecte novamente para controlar a luz.');
}

connect.onclick = async () => {
  if (channel) {
    device.gatt.disconnect();
    disconnected();
    return;
  }
  busy = true;
  update('Selecione OF10 ou MELK-OF10 na lista do Bluetooth.');
  try {
    const selected = await navigator.bluetooth.requestDevice({
      filters: [{namePrefix: 'OF10'}, {namePrefix: 'MELK-OF10'}],
      optionalServices: [0xfff0]
    });
    device?.removeEventListener('gattserverdisconnected', disconnected);
    device = selected;
    device.addEventListener('gattserverdisconnected', disconnected);
    const server = await device.gatt.connect();
    const service = await server.getPrimaryService(0xfff0);
    const characteristic = await service.getCharacteristic(0xfff3);
    if (!characteristic.properties.writeWithoutResponse && !characteristic.properties.write)
      throw new Error('O controlador não aceita escrita em FFF3.');
    channel = characteristic;
    update('Conectado a ' + device.name + '. Escolha ligar ou desligar.');
  } catch (error) {
    device?.gatt?.disconnect();
    update(error.name === 'NotFoundError'
      ? 'Fita indisponível ou seleção cancelada. Confira a alimentação, feche o Magic Lantern no iPhone e tente novamente.'
      : 'Falha ao conectar. ' + error.message);
  } finally {
    busy = false;
    update(statusText.textContent);
  }
};

async function power(enabled) {
  if (!channel || busy) return;
  busy = true;
  update('Enviando comando…');
  const target = channel;
  async function write(bytes) {
    const data = Uint8Array.from(bytes);
    if (target.properties.writeWithoutResponse) await target.writeValueWithoutResponse(data);
    else await target.writeValueWithResponse(data);
  }
  try {
    if (!initialized) {
      await write([126, 7, 131]);
      await write([126, 4, 4]);
      initialized = true;
    }
    await write(enabled ? [126,4,4,240,0,1,255,0,239] : [126,4,4,0,0,0,255,0,239]);
    update(enabled ? 'Comando de ligar enviado.' : 'Comando de desligar enviado.');
  } catch (error) {
    initialized = false;
    update('Falha ao enviar o comando. ' + error.message);
  } finally {
    busy = false;
    update(statusText.textContent);
  }
}
on.onclick = () => power(true);
off.onclick = () => power(false);
if (!navigator.bluetooth) update('Abra este aplicativo no Chrome ou Edge para acessar o Bluetooth.');
