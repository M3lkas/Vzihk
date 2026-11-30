using System;
using System.Linq;
using UnityEngine;

namespace Vzihk.Prediction
{
    public sealed partial class PredictionDemo
    {
        private bool securityPanel;
        private SecurityDemo securityDemo;
        private void OpenSecurityLab() {securityDemo=SecurityDemo.Run();securityPanel=true;}
        private void DrawSecurityLab(float width,float height)
        {
            GUILayout.BeginArea(new Rect((width-900)/2,25,900,height-50),box);
            GUILayout.Label("Практика 6 · защита UDP",title);
            GUILayout.Label("Локальная криптопроверка в памяти · X25519 / HKDF-SHA256 / AES-256-GCM",small);
            GUILayout.Space(14);
            if(securityDemo.Error!=null) GUILayout.Label(securityDemo.Error,label);
            else
            {
                GUILayout.Label(securityDemo.Passed?"Все 5 проверок пройдены":"Есть ошибка защиты",label);
                GUILayout.Label("1. Обе стороны получили одинаковые ключи: "+Yes(securityDemo.KeysMatch)+
                    "\n2. Сообщение расшифровано без потери данных: "+Yes(securityDemo.Decrypted)+
                    "\n3. Изменённый байт отклонён: "+Yes(securityDemo.TamperRejected)+
                    "\n4. Перехваченный пакет нельзя применить повторно: "+Yes(securityDemo.ReplayRejected)+
                    "\n5. Изменённый заголовок отклонён: "+Yes(securityDemo.HeaderRejected),label);
                GUILayout.Space(14);
                GUILayout.Label("До: VZIHK NITRO throttle=1 lap=5",label);
                GUILayout.Label("После: открытый заголовок + ID сессии + nonce + шифртекст + тег",small);
                for(int start=0;start<securityDemo.After.Length;start+=24)
                    GUILayout.Label(string.Join(" ",securityDemo.After.Skip(start).Take(24).Select(b=>b.ToString("X2"))),small);
                GUILayout.Space(10);
                GUILayout.Label("Ключи на экран не выводятся. При повторе создаются новые ключи и другой шифртекст.\n"+
                    "В обычной гонке защита включена автоматически. Счётчики — в меню по Tab.\n"+
                    "Здесь проверяются алгоритмы. Настоящий UDP проверяется отдельным тестом;\n"+
                    "Wireshark-захват и подключение через внешний прокси выполняются отдельно.",small);
            }
            GUILayout.FlexibleSpace();
            if(GUILayout.Button("Повторить криптопроверку",button))securityDemo=SecurityDemo.Run();
            if(GUILayout.Button("Вернуться в меню",button))securityPanel=false;
            GUILayout.EndArea();
        }
        private static string Yes(bool value)=>value?"ДА":"НЕТ";
    }
}
