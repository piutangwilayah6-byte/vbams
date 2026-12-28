using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace CardboardXR.Demos.Labels
{
    // Attached to an M3Button for gaze + tap-and-hold push-to-talk.
    public sealed class HoldButtonHandler : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerExitHandler
    {
        public event Action HoldStarted;
        public event Action HoldEnded;

        bool m_Holding;

        public bool IsHolding => m_Holding;

        public void OnPointerDown(PointerEventData eventData)
        {
            if (m_Holding)
                return;
            m_Holding = true;
            HoldStarted?.Invoke();
        }

        public void OnPointerUp(PointerEventData eventData) => Release();

        public void OnPointerExit(PointerEventData eventData) => Release();

        void OnDisable() => Release();

        public void Release()
        {
            if (!m_Holding)
                return;
            m_Holding = false;
            HoldEnded?.Invoke();
        }
    }
}
