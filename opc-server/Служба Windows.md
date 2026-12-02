# Industrial OPC Bridge как служба Windows

## Установка

В приложении открой **OPC UA → Служба Windows… → Установить службу…** и подтверди запрос Windows. Служба получит копию текущего проекта. Когда установка завершится, в том же окне появится кнопка **«Запустить службу»**.

Для установки из PowerShell:

1. Сохрани XML-проект в обычном окне Industrial OPC Bridge. Останови сервер в окне программы, если служба будет использовать тот же адрес и порт OPC UA или тот же COM-порт.
2. Распакуй архив. Открой **Windows PowerShell от имени администратора**, перейди в папку с распакованными файлами и выполни:

   ```powershell
   .\Install-BridgeService.ps1 -Project 'C:\OPC\plant.xml'
   Start-Service ModbusOpcBridge
   Get-Service ModbusOpcBridge
   ```

Служба **Industrial OPC Bridge** запускается автоматически при последующих загрузках Windows и работает под учётной записью LocalService. Служба, установленная предыдущей версией, может отображаться как **Modbus OPC Bridge**. Системное имя в обоих случаях — `ModbusOpcBridge`. Папку установки скрипт выводит после регистрации. По умолчанию это `Modbus OPC Bridge Service` в Program Files. Файл `service-data\service.log` содержит результат последнего запуска, адрес OPC UA и сведения об остановке. Для чтения журнала открой PowerShell от имени администратора.

Запуск и остановка установленной службы также доступны в приложении через меню **OPC UA → Служба Windows…**. Windows может запросить права администратора для выполнения команды.

## Сетевые сертификаты

Служба создаёт собственный сертификат при первом запуске с включённым сетевым режимом. Его открытая часть появляется в папке установки в `service-data\network-pki\own-<IPv4>\certs`. Добавь её в доверенные сертификаты SCADA-клиента.

Чтобы добавить сертификат SCADA-клиента, останови службу и выполни команды из PowerShell от имени администратора. Укажи папку установки, которую вывел скрипт, и путь к открытому DER-сертификату приложения SCADA.

```powershell
$install = 'C:\Program Files\Modbus OPC Bridge Service'
$trusted = Join-Path $install 'service-data\network-pki\trusted\certs'
Stop-Service ModbusOpcBridge
New-Item -ItemType Directory -Path $trusted -Force | Out-Null
Copy-Item -LiteralPath 'C:\OPC\scada.cer' -Destination (Join-Path $trusted 'scada.der')
Start-Service ModbusOpcBridge
```

Для нескольких клиентов используй отдельный файл `.der` для каждого сертификата. После отзыва доверия к сертификату перезапусти службу.

## Замена проекта

Останови службу, замени `project.xml` в папке установки сохранённым проектом и снова запусти службу. Оригинал проекта можно редактировать в обычном окне программы. При изменении IPv4 у сервера появится новый сертификат.
