import { tl } from './index';

export function displayNodeName(name: string, address: string): string {
  switch (name) {
    case '阿里云-上海':
      return address === 'tcp://8.133.218.210:25565' ? tl(name, 'Alibaba Cloud – Shanghai') : name;
    case '青云香港节点':
      return address === 'wss://mctiers.pmhs.top:443' ? tl(name, 'QingCloud – Hong Kong') : name;
    case '上海火山云':
      return address === 'tcp://et1.fuis.top:11010' ? tl(name, 'Volcengine – Shanghai') : name;
    case '海波美国节点': return address === 'udp://us01.225284.xyz:11010' ? tl(name, 'Haibo US Node') : name;
    case '海波中国大陆节点': return address === 'tcp://225284.xyz:11010' ? tl(name, 'Haibo Mainland China Node') : name;
    case '唯爱厦门节点': return address === 'tcp://easytier.weiai.org.cn:11010' ? tl(name, 'Weiai Xiamen Node') : name;
    default: return name;
  }
}

export function lobbyErrorText(error: string): string {
  const busy = '大厅正在连接或已连接，请先退出当前大厅';
  return error.includes(busy)
    ? tl(busy, 'You are already in a lobby or connecting to one. Leave it before trying again.')
    : error;
}
