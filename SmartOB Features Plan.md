# Smart Order Builder 🚀

Smart Order Builder (SmartOB) will be a solution that allows you to manage orders created through a form, the goal is to created an interface mobile friendly that allows you to upload a photo of an item or take a photo and via any AI agent API like opencode/gemini/chatgpt allows the app to communicate with the AI, send the image of the item, specific building stores URLs that have a catalog online store and that allow shopping in the country the URL has been setup for, like freund/vidri/epa in el salvador or any other the user wants to add, the idea is the app check the price of the item if found any match found in those stores and add it to the order for later validation and approval of a person in charge of that process and select the desired option if there are multiple across the stores configured, when approved the app can make the purchase automatically optionally on the selected store that the price and product was approved by this.


## Features the app will support initially

- **Desired AI API setup**: APp should allow setup for multiple AI API to do the lookup and set the active one, if possible display remaining credits/status of the registered APIs. 
- **Stores URLs/Country Setup**: App should allow setup any needed stores URLs the user want's to be used for a product lookup and specify the country the stores is available on based on an available list of countries (Letś start with El Salvador and US).
-  **Automatically submit purchase**: Also, setup credentials used for that store in case the user wants the app to submit the purchase automatically.
-  **Store lookup priority order**: Option to specify the priority on each store so lookup always search on the highest priority store first and continue based on that order if the highest priority has no match for the product.
- **Lookup match sown to the user**: Setup that allows the user to review a second match for a product based on 'The cheapest', 'Best Quality'.
- **Allow the user to optionally check the product on the store site directly via link**
- Multiple items can be added to an order, when the order is created by the technical person this will move to the next person in charge of actually approve the order and review order total. 
