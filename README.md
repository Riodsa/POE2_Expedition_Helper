# PoE2 Expedition OCR, Logbook Rumors & Quick Price Search

โปรแกรม Companion น้ำหนักเบาแบบ Standalone สำหรับ **Path of Exile 2** สร้างด้วย **.NET 8 WPF** — ออกแบบให้ใช้งานคู่กับ **PoE2 Overlay (Overwolf)** หรือ **Exile Exchange 2** ได้อย่างสมบูรณ์โดย **ไม่ชนปุ่ม `Ctrl+D`**, ไม่แตะ Clipboard, ไม่มีแถบ HUD ลอยเกะกะหน้าจอ และ 100% ToS-compliant (ใช้ Screen Capture + Windows Native OCR ไม่ยุ่งกับ Memory ของเกม)

## ฟีเจอร์หลัก
1. **Quick Item Price Search (`Alt+F`)**
   - กด `Alt+F` จากในเกมหรือบนเดสก์ท็อปแล้วพิมพ์ชื่อไอเทมได้ทันที (รองรับพิมพ์ตกตัวอักษร + กรองตาม Category)
   - แสดงราคาสดจาก **poe.ninja (PoE2)** ครบทั้ง **Divine / Exalted / Chaos** พร้อมรูปไอคอนเหรียญจริงจากเกม, กราฟแนวโน้ม 7 วัน, และช่องคูณจำนวน Stack (`Qty`) — กด `Esc` ซ่อนกลับลง System Tray ได้ทันที
2. **Expedition Logbook Island Rumors (`Alt+Q` OCR + ตารางโพย 20 เกาะ)**
   - เวลาเอาเมาส์ชี้เกาะ **Uncharted Waters** ก่อนใช้ Expedition Logbook กด `Alt+Q` (หรือเปิด `Alt+A` Auto-Scan) โปรแกรมจะอ่าน Island Rumors บนหน้าจอแล้วแปะข้อความลอยแบบไร้กรอบบอก **Tier (`[S]` / `[A]` / `[B]` / `[C]`) + ชื่อเกาะ/บอส + จุดเด่น** พร้อมสรุปคำตัดสินว่าควรลง Logbook ไหม
   - มีแท็บ **Logbook Rumors** ในแอปให้ค้นหาและกรองครบทั้ง 20 เกาะ (บันทึกปรับแก้เองได้ที่ `%AppData%\Poe2Overlay\rumors.json`)
3. **Expedition Runeshape Price Overlay (`Alt+Q` / Auto-Scan `Alt+A`)**
   - ใช้ **Windows OCR (`Windows.Media.Ocr`)** สแกนรายการรางวัลบนหน้าต่าง **Runeshape Combinations** แล้วแปะข้อความราคา + ไอคอนเหรียญจริงแบบ **Click-through ไร้กรอบสี** ข้างแต่ละแถว พร้อมคูณจำนวน Stack (`3x = ...`) และติดดาว `★ BEST`

## วิธีใช้งาน
1. ตั้งค่า Display Mode ใน Path of Exile 2 เป็น **Windowed Fullscreen** (หรือ **Windowed**)
2. เปิดแอป **PoE2 Overlay** ได้ทันทีจาก **Start Menu** (กดปุ่ม Windows แล้วพิมพ์ `PoE2 Overlay`), ไอคอนบน **Desktop**, ปักหมุดบน **Taskbar**, หรือเปิดไฟล์เดี่ยว **`dist\Poe2Overlay.exe`** (ไม่ต้องใช้ไฟล์ `.bat` แล้ว)
   - ถ้าแอปกำลังย่ออยู่ใน System Tray แล้วกดเปิดไอคอนซ้ำ หน้าต่างแอปจะเด้งขึ้นมาด้านหน้าให้อัตโนมัติ
   - สามารถเปิดใช้ **เปิดแอปอัตโนมัติพร้อม Windows** ได้ในแท็บ **Settings & Hotkeys**
3. เลือก League ที่เล่นอยู่แล้วกด **Sync** (ระบบซิงค์อัตโนมัติทุก 15 นาที)
4. ตอนเปิดหน้าต่าง **Runeshape Combinations** แนะนำให้กด **`Alt+Shift+Q`** หนึ่งครั้งเพื่อลากกรอบครอบรายการรางวัล (ส่วนเวลาชี้เกาะ Uncharted Waters นอกกรอบ ระบบจะสแกนรอบเคอร์เซอร์ให้อัตโนมัติตอนกด `Alt+Q`)

## คีย์ลัดเริ่มต้น (ปรับแก้ได้ใน Settings & Hotkeys)
| Hotkey | การทำงาน |
| :--- | :--- |
| `Alt+F` | เปิดหน้าต่างค้นหาราคาไอเทม (Quick Price Search) |
| `Alt+Q` | สแกนราคา Runeshape / อ่าน Logbook Island Rumors (OCR) |
| `Alt+A` | เปิด / ปิด โหมด Auto-Scan Expedition |
| `Alt+Shift+Q` | ลากกรอบ Calibrate พื้นที่สแกน Runeshape |
| `Escape` | ซ่อน OCR Overlay / ซ่อนหน้าต่างค้นหากลับลง Tray |

## การ Build, ติดตั้ง / อัปเดตแอป & Test
```powershell
# Build เป็นไฟล์ .exe เดี่ยว (dist\Poe2Overlay.exe) พร้อมติดตั้งลง Windows App (Start Menu + Desktop + Installed Apps)
.\Install-App.ps1

# (ตัวเลือก) หากต้องการไฟล์ Self-Contained สำหรับนำไปเปิดบนเครื่องอื่นที่ยังไม่ได้ลง .NET 8
.\Install-App.ps1 -SelfContained

# Build & Run Test Suite
dotnet build Poe2Overlay.sln --no-restore -c Release -m:1
dotnet run --project Poe2Overlay.Tests\Poe2Overlay.Tests.csproj -c Release --no-build
```

หากต้องการถอนการติดตั้ง สามารถลบได้จาก **Windows Settings → Apps → Installed apps → PoE2 Overlay** ได้เหมือนแอป Windows ทั่วไปครับ
