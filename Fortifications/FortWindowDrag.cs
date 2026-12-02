using UnityEngine;
using UnityEngine.EventSystems;

namespace Fortifications;

public sealed class FortWindowDrag : MonoBehaviour, IDragHandler, IEventSystemHandler
{
	public RectTransform Target;

	public Canvas Root;

	public void OnDrag(PointerEventData eventData)
	{
		if (!((Object)(object)Target == (Object)null))
		{
			float num = (((Object)(object)Root != (Object)null && Root.scaleFactor > 0f) ? Root.scaleFactor : 1f);
			RectTransform target = Target;
			target.anchoredPosition += eventData.delta / num;
		}
	}
}
