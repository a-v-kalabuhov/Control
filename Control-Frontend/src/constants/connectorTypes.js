// Названия лицензируемых типов коннекторов (CONN-07). Порядок блоков задаёт ответ API.
const NAMES = {
  'usr-modbus': 'USR-Modbus',
  'kemro-opc': 'KEBA',
  'opc-ua': 'OPC UA'
}

export const connectorTypeName = code => NAMES[code] ?? code
