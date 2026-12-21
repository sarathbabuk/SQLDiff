import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import path from 'node:path';

const root = path.resolve('../SQLDiff.Client/dist');
const col = (name, type, pk = false, fk = false, nullable = false) => ({ name, dataType: type, nullable, isPrimaryKey: pk, isForeignKey: fk });
const tables = [
  { id: 'customers', schema: 'sales', name: 'Customers', columns: [col('CustomerId','int',true),col('Name','nvarchar(120)'),col('ManagerId','int',false,true,true)] },
  { id: 'orders', schema: 'sales', name: 'Orders', columns: [col('OrderId','bigint',true),col('CustomerId','int',false,true),col('Total','decimal(18,2)'),col('Note <script>','nvarchar(250)',false,false,true)] },
  { id: 'items', schema: 'sales', name: 'OrderItems', columns: [col('OrderId','bigint',true,true),col('LineNumber','int',true),col('ProductId','int',false,true),col('Quantity','int')] },
  { id: 'products', schema: 'inventory', name: 'Products', columns: [col('ProductId','int',true),col('Name','nvarchar(120)'),col('Price','decimal(18,2)')] },
];
const fk = (id, source, target, sourceColumns, targetColumns) => ({ id, name: id, sourceTableId: source, targetTableId: target, sourceColumns, targetSchema: tables.find(t=>t.id===target).schema,targetTable: tables.find(t=>t.id===target).name,targetColumns,updateRule:'NO ACTION',deleteRule:'NO ACTION' });
const graph = { provider:'SqlServer',database:'DiagramFixture',databaseVersion:'fixture',generatedAt:new Date().toISOString(),tables,relationships:[fk('FK_Orders_Customers','orders','customers',['CustomerId'],['CustomerId']),fk('FK_Items_Orders','items','orders',['OrderId'],['OrderId']),fk('FK_Items_Products','items','products',['ProductId'],['ProductId']),fk('FK_Manager','customers','customers',['ManagerId'],['CustomerId'])],warnings:[] };
const server = createServer(async (req,res) => {
  try {
    const pathname = new URL(req.url,'http://127.0.0.1').pathname;
    if (pathname.startsWith('/api/')) {
      req.resume(); res.setHeader('Content-Type','application/json');
      res.end(JSON.stringify(pathname==='/api/schema-diagram'?graph:pathname.startsWith('/api/profiles')?{profiles:[],recents:[]}:{projects:[],workspace:[],activeTabId:''}));return;
    }
    const file = path.resolve(root,pathname==='/'?'index.html':'.'+decodeURIComponent(pathname));
    if(!file.startsWith(root+path.sep)) {res.writeHead(403).end();return;}
    res.setHeader('Content-Type',file.endsWith('.js')?'text/javascript':file.endsWith('.css')?'text/css':file.endsWith('.svg')?'image/svg+xml':'text/html');
    res.end(await readFile(file));
  } catch {res.writeHead(404).end();}
});
server.listen(0,'127.0.0.1',()=>console.log('DIAGRAM_UI_URL=http://127.0.0.1:'+server.address().port));
process.stdin.resume();process.stdin.on('data',input=>{if(input.toString().trim()==='stop')server.close(()=>process.exit(0));});
